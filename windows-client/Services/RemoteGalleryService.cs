using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ComfyEverywhere.Models;
using FluentFTP;
using SMBLibrary;
using SMBLibrary.Client;

namespace ComfyEverywhere.Services;

public class RemoteGalleryService
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"
    };

    private static bool IsImageFile(string name)
    {
        var ext = Path.GetExtension(name);
        return !string.IsNullOrEmpty(ext) && ImageExts.Contains(ext);
    }

    public async Task<string> TestSmbAsync(GallerySourceConfig config, CancellationToken ct = default)
    {
        var listing = await ListSmbDirectoryAsync(config, "", ct);
        return $"SMB 连接成功：检测到 {listing.Folders.Count} 个子目录，{listing.Images.Count} 张图片";
    }

    public async Task<string> TestFtpAsync(GallerySourceConfig config, CancellationToken ct = default)
    {
        var listing = await ListFtpDirectoryAsync(config, "", ct);
        return $"FTP 连接成功：检测到 {listing.Folders.Count} 个子目录，{listing.Images.Count} 张图片";
    }

    public async Task<string> TestWebDavAsync(GallerySourceConfig config, CancellationToken ct = default)
    {
        var listing = await ListWebDavDirectoryAsync(config, "", ct);
        return $"WebDAV 连接成功：检测到 {listing.Folders.Count} 个子目录，{listing.Images.Count} 张图片";
    }

    private readonly object _webDavClientLock = new();
    private string _cachedWebDavKey = "";
    private HttpClient? _cachedWebDavClient;
    private HttpClient? _cachedWebDavTls12Client;

    private HttpClient GetWebDavClient(GallerySourceConfig config, bool forceTls12 = false)
    {
        var key = $"{config.WebDavTrustSelfSignedSsl}";
        lock (_webDavClientLock)
        {
            if (_cachedWebDavKey != key || _cachedWebDavClient == null || _cachedWebDavTls12Client == null)
            {
                _cachedWebDavClient?.Dispose();
                _cachedWebDavTls12Client?.Dispose();
                _cachedWebDavKey = key;
                _cachedWebDavClient = BuildSocketsWebDavClient(config.WebDavTrustSelfSignedSsl, forceTls12: false);
                _cachedWebDavTls12Client = BuildSocketsWebDavClient(config.WebDavTrustSelfSignedSsl, forceTls12: true);
            }
            return forceTls12 ? _cachedWebDavTls12Client : _cachedWebDavClient;
        }
    }

    private static HttpClient BuildSocketsWebDavClient(bool trustSelfSignedSsl, bool forceTls12)
    {
        var sslOptions = new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = forceTls12 ? SslProtocols.Tls12 : (SslProtocols.Tls12 | SslProtocols.Tls13),
            // Prevent Windows Schannel OCSP/CRL revocation failures on CDN redirects (e.g. PikPak behind proxy/ISP)
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        };
        if (trustSelfSignedSsl)
        {
            sslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // Manual redirect so Basic Auth is NEVER leaked to cross-host signed CDN URLs!
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            MaxConnectionsPerServer = 4,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            SslOptions = sslOptions
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ComfyEverywhere/1.1");
        return client;
    }

    private static AuthenticationHeaderValue? BuildWebDavAuthHeader(GallerySourceConfig config)
    {
        var user = (config.WebDavUsername ?? "").Trim();
        var pass = config.WebDavPassword ?? "";
        if (string.IsNullOrEmpty(user) && string.IsNullOrEmpty(pass)) return null;
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"));
        return new AuthenticationHeaderValue("Basic", token);
    }

    private async Task<HttpResponseMessage> SendWebDavWithRedirectsAsync(
        GallerySourceConfig config,
        Func<Uri, bool, HttpRequestMessage> requestFactory,
        Uri initialUri,
        CancellationToken ct)
    {
        var authHeader = BuildWebDavAuthHeader(config);
        var originalHost = initialUri.Host;

        Exception? lastSslEx = null;
        foreach (var forceTls12 in new[] { false, true })
        {
            var client = GetWebDavClient(config, forceTls12);
            var currentUri = initialUri;
            try
            {
                for (int hop = 0; hop < 6; hop++)
                {
                    bool isSameHost = string.Equals(currentUri.Host, originalHost, StringComparison.OrdinalIgnoreCase);
                    using var req = requestFactory(currentUri, hop == 0);
                    req.Version = HttpVersion.Version11;
                    req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    if (isSameHost && authHeader != null)
                        req.Headers.Authorization = authHeader;

                    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    var code = (int)resp.StatusCode;
                    if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null)
                    {
                        var nextUri = resp.Headers.Location.IsAbsoluteUri
                            ? resp.Headers.Location
                            : new Uri(currentUri, resp.Headers.Location);
                        resp.Dispose();
                        currentUri = nextUri;
                        continue;
                    }
                    return resp;
                }
                throw new InvalidOperationException("WebDAV 重定向次数过多");
            }
            catch (HttpRequestException ex) when (!forceTls12 && IsSslOrTlsException(ex))
            {
                lastSslEx = ex;
                // Automatically retry once with TLS 1.2 + HTTP/1.1 (fixes PikPak & CDN TLS 1.3 resets)
            }
        }
        throw BuildFriendlySslException(lastSslEx!);
    }

    private static bool IsSslOrTlsException(Exception ex)
    {
        for (var cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is AuthenticationException || cur is IOException ||
                cur.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                cur.Message.Contains("TLS", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static Exception BuildFriendlySslException(Exception ex)
    {
        var deepest = ex;
        while (deepest.InnerException != null) deepest = deepest.InnerException;
        var detail = deepest.Message;
        var hint = detail.Contains("remote certificate", StringComparison.OrdinalIgnoreCase) ||
                   detail.Contains("Authentication", StringComparison.OrdinalIgnoreCase)
            ? "（可在「设置 → WebDAV」中尝试开启「信任自签名证书」）"
            : "（若使用代理软件如 Clash，请确保其代理规则包含目标网盘下载域名或开启系统代理/TUN 模式）";
        return new InvalidOperationException($"SSL/TLS 连接失败：{detail}{hint}", ex);
    }

    private static string EncodeWebDavPath(string path)
    {
        return string.Join("/",
            path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(seg => Uri.EscapeDataString(seg)));
    }

    public async Task<RemoteGalleryListing> ListWebDavDirectoryAsync(
        GallerySourceConfig config,
        string subPath,
        CancellationToken ct = default)
    {
        var rawUrl = (config.WebDavUrl ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(rawUrl))
            throw new ArgumentException("请填写 WebDAV 服务地址（如 https://nas.example.com:5006/dav）");

        var normalizedBase = rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? rawUrl
            : "http://" + rawUrl;

        var baseSub = (config.WebDavPath ?? "").Trim().Replace('\\', '/').Trim('/');
        var extraSub = (subPath ?? "").Trim().Replace('\\', '/').Trim('/');
        var combinedSub = string.Join("/", new[] { baseSub, extraSub }.Where(s => !string.IsNullOrEmpty(s)));
        var targetUrl = string.IsNullOrEmpty(combinedSub)
            ? $"{normalizedBase}/"
            : $"{normalizedBase}/{EncodeWebDavPath(combinedSub)}/";

        const string propfindBody = """
<?xml version="1.0" encoding="utf-8"?>
<d:propfind xmlns:d="DAV:">
  <d:prop>
    <d:resourcetype/>
    <d:getcontentlength/>
    <d:getlastmodified/>
    <d:displayname/>
  </d:prop>
</d:propfind>
""";

        var reqUri = new Uri(targetUrl);
        using var resp = await SendWebDavWithRedirectsAsync(
            config,
            (uri, _) =>
            {
                var r = new HttpRequestMessage(new HttpMethod("PROPFIND"), uri);
                r.Headers.Add("Depth", "1");
                r.Content = new StringContent(propfindBody, Encoding.UTF8, "application/xml");
                return r;
            },
            reqUri,
            ct);

        var code = (int)resp.StatusCode;
        if (code is 401 or 403)
            throw new InvalidOperationException($"WebDAV 认证失败 (HTTP {code})，请检查用户名与密码");
        if (code < 200 || code >= 300)
            throw new InvalidOperationException($"WebDAV 请求失败 (HTTP {code})，请检查地址与目录路径");

        var xmlStr = await resp.Content.ReadAsStringAsync(ct);
        var reqPathDecoded = Uri.UnescapeDataString(reqUri.AbsolutePath).TrimEnd('/');

        var folders = new List<RemoteDirectoryEntry>();
        var images = new List<GalleryItem>();

        var doc = XDocument.Parse(xmlStr);
        foreach (var responseEl in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
        {
            var hrefRaw = responseEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? "";
            if (string.IsNullOrEmpty(hrefRaw)) continue;
            if (!Uri.TryCreate(reqUri, hrefRaw, out var resolvedUri)) continue;

            var entryPathDecoded = Uri.UnescapeDataString(resolvedUri.AbsolutePath).TrimEnd('/');
            if (string.Equals(entryPathDecoded, reqPathDecoded, StringComparison.OrdinalIgnoreCase)) continue;

            var propEls = responseEl.Descendants().Where(e => e.Name.LocalName.Equals("prop", StringComparison.OrdinalIgnoreCase)).ToList();
            bool isCollection = propEls.Descendants().Any(e => e.Name.LocalName.Equals("collection", StringComparison.OrdinalIgnoreCase));
            var displayName = propEls.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("displayname", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? "";
            var lenStr = propEls.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("getcontentlength", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? "";
            var modStr = propEls.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("getlastmodified", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? "";

            long.TryParse(lenStr, out var contentLength);
            long modMs = 0;
            if (!string.IsNullOrEmpty(modStr) &&
                DateTimeOffset.TryParse(modStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            {
                modMs = dto.ToUnixTimeMilliseconds();
            }

            var leaf = entryPathDecoded.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? displayName;
            if (string.IsNullOrWhiteSpace(leaf) || leaf == "." || leaf == "..") continue;

            var relChild = string.IsNullOrEmpty(extraSub) ? leaf : $"{extraSub}/{leaf}";
            if (isCollection || hrefRaw.EndsWith('/'))
            {
                folders.Add(new RemoteDirectoryEntry { Name = leaf, FullPath = relChild });
            }
            else if (IsImageFile(leaf))
            {
                var fullUrl = resolvedUri.AbsoluteUri;
                images.Add(new GalleryItem
                {
                    Id = $"webdav_{fullUrl}_{modMs}",
                    Filename = leaf,
                    Subfolder = extraSub,
                    Type = "webdav",
                    ImageUrl = fullUrl,
                    SourceType = GallerySourceType.WebDav,
                    RemotePath = fullUrl,
                    FileSizeBytes = contentLength,
                    ModifiedAt = modMs
                });
            }
        }

        return new RemoteGalleryListing
        {
            CurrentPath = extraSub,
            Folders = folders.GroupBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            Images = images.GroupBy(i => i.Id).Select(g => g.First())
                .OrderByDescending(i => i.ModifiedAt).ToList()
        };
    }

    public async Task<byte[]> ReadWebDavBytesAsync(GallerySourceConfig config, string remoteUrl, CancellationToken ct = default)
    {
        var uri = new Uri(remoteUrl);
        using var resp = await SendWebDavWithRedirectsAsync(
            config,
            (target, _) => new HttpRequestMessage(HttpMethod.Get, target),
            uri,
            ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"读取 WebDAV 图片失败 (HTTP {(int)resp.StatusCode})");
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public Task<RemoteGalleryListing> ListLocalDirectoryAsync(
        GallerySourceConfig config,
        string subPath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var baseDir = (config.LocalFolderPath ?? "").Trim();
            if (string.IsNullOrEmpty(baseDir))
                throw new ArgumentException("请先选择一个本地文件夹路径作为画廊目录");
            if (!Directory.Exists(baseDir))
                throw new DirectoryNotFoundException($"本地文件夹不存在或无法访问：{baseDir}");

            var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var cleanSub = (subPath ?? "").Trim().Replace('\\', '/').Trim('/');
            var targetDir = string.IsNullOrEmpty(cleanSub)
                ? fullBase
                : Path.GetFullPath(Path.Combine(fullBase, cleanSub.Replace('/', Path.DirectorySeparatorChar)));

            // Prevent escaping outside the configured root directory
            if (!targetDir.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
            {
                targetDir = fullBase;
                cleanSub = "";
            }
            if (!Directory.Exists(targetDir))
                throw new DirectoryNotFoundException($"目录不存在：{targetDir}");

            var folders = new List<RemoteDirectoryEntry>();
            var images = new List<GalleryItem>();
            var dirInfo = new DirectoryInfo(targetDir);

            foreach (var sub in dirInfo.EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                if ((sub.Attributes & System.IO.FileAttributes.Hidden) != 0 ||
                    (sub.Attributes & System.IO.FileAttributes.System) != 0)
                    continue;
                var relChild = string.IsNullOrEmpty(cleanSub) ? sub.Name : $"{cleanSub}/{sub.Name}";
                folders.Add(new RemoteDirectoryEntry
                {
                    Name = sub.Name,
                    FullPath = relChild
                });
            }

            foreach (var file in dirInfo.EnumerateFiles())
            {
                ct.ThrowIfCancellationRequested();
                if (!IsImageFile(file.Name)) continue;
                var modMs = new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                images.Add(new GalleryItem
                {
                    Id = $"local_{file.FullName}_{modMs}",
                    Filename = file.Name,
                    Subfolder = cleanSub,
                    Type = "local",
                    ImageUrl = file.FullName,
                    SourceType = GallerySourceType.LocalFolder,
                    RemotePath = file.FullName,
                    FileSizeBytes = file.Length,
                    ModifiedAt = modMs
                });
            }

            return new RemoteGalleryListing
            {
                CurrentPath = cleanSub,
                Folders = folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                Images = images.OrderByDescending(i => i.ModifiedAt).ToList()
            };
        }, ct);
    }

    public Task<byte[]> ReadLocalBytesAsync(string fullPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            throw new FileNotFoundException($"找不到本地图片文件：{fullPath}");
        return File.ReadAllBytesAsync(fullPath, ct);
    }

    private static async Task<IPAddress> ResolveHostAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        var addrs = await Dns.GetHostAddressesAsync(host, ct);
        return addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? addrs.FirstOrDefault()
            ?? throw new InvalidOperationException($"无法解析主机地址：{host}");
    }

    private sealed class CustomPortSmb2Client : SMB2Client
    {
        public bool ConnectWithPort(IPAddress serverAddress, int port) =>
            Connect(serverAddress, SMBTransportType.DirectTCPTransport, port);
    }

    private static async Task<SMB2Client> ConnectSmbClientAsync(GallerySourceConfig config, CancellationToken ct)
    {
        var host = (config.SmbHost ?? "").Trim();
        var port = Math.Clamp(config.SmbPort <= 0 ? 445 : config.SmbPort, 1, 65535);
        var ip = await ResolveHostAsync(host, ct);

        return await Task.Run<SMB2Client>(() =>
        {
            var client = new CustomPortSmb2Client();
            var connected = client.ConnectWithPort(ip, port);

            if (!connected)
                throw new InvalidOperationException($"无法连接到 SMB 服务器 {host}:{port}");

            var user = (config.SmbUsername ?? "").Trim();
            var pass = config.SmbPassword ?? "";
            var domain = (config.SmbDomain ?? "").Trim();
            var loginStatus = string.IsNullOrEmpty(user)
                ? client.Login("", "Guest", "")
                : client.Login(domain, user, pass);

            if (loginStatus != NTStatus.STATUS_SUCCESS)
            {
                client.Disconnect();
                throw new InvalidOperationException($"SMB 登录失败 ({loginStatus})，请检查用户名与密码");
            }
            return client;
        }, ct);
    }

    public async Task<RemoteGalleryListing> ListSmbDirectoryAsync(
        GallerySourceConfig config,
        string subPath,
        CancellationToken ct = default)
    {
        var host = (config.SmbHost ?? "").Trim();
        var shareName = (config.SmbShare ?? "").Trim().Trim('/', '\\');
        if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(shareName))
            throw new ArgumentException("请填写 SMB 主机地址与共享名称");

        var baseSub = (config.SmbPath ?? "").Trim().Replace('/', '\\').Trim('\\');
        var extraSub = (subPath ?? "").Trim().Replace('/', '\\').Trim('\\');
        var effectivePath = string.Join("\\", new[] { baseSub, extraSub }.Where(s => !string.IsNullOrEmpty(s)));

        var client = await ConnectSmbClientAsync(config, ct);
        return await Task.Run(() =>
        {
            ISMBFileStore? store = null;
            try
            {
                store = client.TreeConnect(shareName, out var treeStatus);
                if (store == null || treeStatus != NTStatus.STATUS_SUCCESS)
                    throw new InvalidOperationException($"无法打开共享目录「{shareName}」({treeStatus})");

                var status = store.CreateFile(
                    out var dirHandle,
                    out _,
                    effectivePath,
                    AccessMask.GENERIC_READ,
                    SMBLibrary.FileAttributes.Directory,
                    ShareAccess.Read | ShareAccess.Write,
                    CreateDisposition.FILE_OPEN,
                    CreateOptions.FILE_DIRECTORY_FILE,
                    null);

                if (status != NTStatus.STATUS_SUCCESS)
                    throw new InvalidOperationException($"无法访问目录「{effectivePath}」({status})");

                var folders = new List<RemoteDirectoryEntry>();
                var images = new List<GalleryItem>();

                try
                {
                    var qStatus = store.QueryDirectory(out var fileList, dirHandle, "*", FileInformationClass.FileDirectoryInformation);
                    if (qStatus == NTStatus.STATUS_SUCCESS || qStatus == NTStatus.STATUS_NO_MORE_FILES)
                    {
                        foreach (var info in fileList.OfType<FileDirectoryInformation>())
                        {
                            var name = info.FileName;
                            if (string.IsNullOrEmpty(name) || name == "." || name == "..") continue;
                            bool isDir = (info.FileAttributes & SMBLibrary.FileAttributes.Directory) != 0;
                            var relChild = string.IsNullOrEmpty(extraSub) ? name : $"{extraSub}\\{name}";
                            var fullSharePath = string.IsNullOrEmpty(effectivePath) ? name : $"{effectivePath}\\{name}";

                            if (isDir)
                            {
                                folders.Add(new RemoteDirectoryEntry
                                {
                                    Name = name,
                                    FullPath = relChild.Replace('\\', '/')
                                });
                            }
                            else if (IsImageFile(name))
                            {
                                var modMs = new DateTimeOffset(info.LastWriteTime.ToUniversalTime()).ToUnixTimeMilliseconds();
                                images.Add(new GalleryItem
                                {
                                    Id = $"smb_{shareName}_{fullSharePath}_{modMs}",
                                    Filename = name,
                                    Subfolder = extraSub.Replace('\\', '/'),
                                    Type = "smb",
                                    ImageUrl = $"smb://{shareName}/{fullSharePath.Replace('\\', '/')}",
                                    SourceType = GallerySourceType.Smb,
                                    RemotePath = fullSharePath,
                                    FileSizeBytes = info.EndOfFile,
                                    ModifiedAt = modMs
                                });
                            }
                        }
                    }
                }
                finally
                {
                    store.CloseFile(dirHandle);
                }

                return new RemoteGalleryListing
                {
                    CurrentPath = extraSub.Replace('\\', '/'),
                    Folders = folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                    Images = images.OrderByDescending(i => i.ModifiedAt).ToList()
                };
            }
            finally
            {
                try { store?.Disconnect(); } catch { }
                try { client.Logoff(); } catch { }
                try { client.Disconnect(); } catch { }
            }
        }, ct);
    }

    public async Task<byte[]> ReadSmbBytesAsync(
        GallerySourceConfig config,
        string remotePath,
        CancellationToken ct = default)
    {
        var shareName = (config.SmbShare ?? "").Trim().Trim('/', '\\');
        var smbPath = (remotePath ?? "").Replace('/', '\\').TrimStart('\\');

        var client = await ConnectSmbClientAsync(config, ct);
        return await Task.Run(() =>
        {
            ISMBFileStore? store = null;
            try
            {
                store = client.TreeConnect(shareName, out var treeStatus);
                if (store == null || treeStatus != NTStatus.STATUS_SUCCESS)
                    throw new InvalidOperationException($"无法打开共享目录「{shareName}」");

                var status = store.CreateFile(
                    out var fileHandle,
                    out _,
                    smbPath,
                    AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE,
                    SMBLibrary.FileAttributes.Normal,
                    ShareAccess.Read,
                    CreateDisposition.FILE_OPEN,
                    CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT,
                    null);

                if (status != NTStatus.STATUS_SUCCESS)
                    throw new InvalidOperationException($"无法读取 SMB 文件：{smbPath} ({status})");

                try
                {
                    using var ms = new MemoryStream();
                    long offset = 0;
                    int maxRead = Math.Max(65536, (int)client.MaxReadSize);
                    while (true)
                    {
                        var rStatus = store.ReadFile(out var chunk, fileHandle, offset, maxRead);
                        if (rStatus == NTStatus.STATUS_END_OF_FILE || chunk == null || chunk.Length == 0)
                            break;
                        if (rStatus != NTStatus.STATUS_SUCCESS)
                            throw new InvalidOperationException($"读取 SMB 数据失败 ({rStatus})");
                        ms.Write(chunk, 0, chunk.Length);
                        offset += chunk.Length;
                    }
                    return ms.ToArray();
                }
                finally
                {
                    store.CloseFile(fileHandle);
                }
            }
            finally
            {
                try { store?.Disconnect(); } catch { }
                try { client.Logoff(); } catch { }
                try { client.Disconnect(); } catch { }
            }
        }, ct);
    }

    private static AsyncFtpClient CreateFtpClient(GallerySourceConfig config)
    {
        var host = (config.FtpHost ?? "").Trim();
        var port = Math.Clamp(config.FtpPort <= 0 ? 21 : config.FtpPort, 1, 65535);
        var user = string.IsNullOrWhiteSpace(config.FtpUsername) ? "anonymous" : config.FtpUsername.Trim();
        var pass = config.FtpPassword ?? "";

        var ftpConfig = new FtpConfig
        {
            ConnectTimeout = 10000,
            ReadTimeout = 15000,
            DataConnectionConnectTimeout = 10000,
            DataConnectionReadTimeout = 15000,
            DataConnectionType = config.FtpPassiveMode
                ? FtpDataConnectionType.AutoPassive
                : FtpDataConnectionType.AutoActive,
            // Critical for FRP/NAT FTP servers where passive reply IP may differ from control host
            DataConnectionEncryption = false
        };

        var client = new AsyncFtpClient(host, user, pass, port, ftpConfig)
        {
            Encoding = Encoding.UTF8
        };
        return client;
    }

    public async Task<RemoteGalleryListing> ListFtpDirectoryAsync(
        GallerySourceConfig config,
        string subPath,
        CancellationToken ct = default)
    {
        var host = (config.FtpHost ?? "").Trim();
        if (string.IsNullOrEmpty(host))
            throw new ArgumentException("请填写 FTP 主机地址");

        var baseDir = (config.FtpPath ?? "/").Trim();
        if (string.IsNullOrEmpty(baseDir)) baseDir = "/";
        baseDir = baseDir.TrimEnd('/');
        var cleanSub = (subPath ?? "").Trim().Trim('/');

        string effectiveDir;
        if (string.IsNullOrEmpty(cleanSub))
            effectiveDir = string.IsNullOrEmpty(baseDir) ? "/" : baseDir;
        else if (string.IsNullOrEmpty(baseDir) || baseDir == "/")
            effectiveDir = "/" + cleanSub;
        else
            effectiveDir = $"{baseDir}/{cleanSub}";

        await using var client = CreateFtpClient(config);
        await client.Connect(ct);
        var entries = await client.GetListing(effectiveDir, FtpListOption.Auto, ct);

        var folders = new List<RemoteDirectoryEntry>();
        var images = new List<GalleryItem>();

        foreach (var item in entries)
        {
            var name = item.Name;
            if (string.IsNullOrEmpty(name) || name == "." || name == "..") continue;
            var relChild = string.IsNullOrEmpty(cleanSub) ? name : $"{cleanSub}/{name}";
            var fullRemote = effectiveDir == "/" ? $"/{name}" : $"{effectiveDir}/{name}";

            if (item.Type == FtpObjectType.Directory)
            {
                folders.Add(new RemoteDirectoryEntry
                {
                    Name = name,
                    FullPath = relChild
                });
            }
            else if (item.Type == FtpObjectType.File && IsImageFile(name))
            {
                var modMs = item.Modified == DateTime.MinValue
                    ? 0L
                    : new DateTimeOffset(item.Modified.ToUniversalTime()).ToUnixTimeMilliseconds();
                images.Add(new GalleryItem
                {
                    Id = $"ftp_{fullRemote}_{modMs}",
                    Filename = name,
                    Subfolder = cleanSub,
                    Type = "ftp",
                    ImageUrl = $"ftp://{host}{fullRemote}",
                    SourceType = GallerySourceType.Ftp,
                    RemotePath = fullRemote,
                    FileSizeBytes = Math.Max(0, item.Size),
                    ModifiedAt = modMs
                });
            }
        }

        return new RemoteGalleryListing
        {
            CurrentPath = cleanSub,
            Folders = folders.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            Images = images.OrderByDescending(i => i.ModifiedAt).ToList()
        };
    }

    public async Task<byte[]> ReadFtpBytesAsync(
        GallerySourceConfig config,
        string remotePath,
        CancellationToken ct = default)
    {
        await using var client = CreateFtpClient(config);
        await client.Connect(ct);
        var bytes = await client.DownloadBytes(remotePath, ct);
        if (bytes == null || bytes.Length == 0)
            throw new InvalidOperationException($"无法读取远程文件：{remotePath}");
        return bytes;
    }

    // ==================== File & Folder Management (Create / Rename / Move / Delete) ====================

    private static string ValidateSafeName(string rawName)
    {
        var name = (rawName ?? "").Trim();
        if (string.IsNullOrEmpty(name) || name == "." || name == "..")
            throw new ArgumentException("名称不能为空且不能为 . 或 ..");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            throw new ArgumentException("名称不能包含斜杠或系统非法字符");
        return name;
    }

    private static string ResolveLocalDir(GallerySourceConfig config, string subPath)
    {
        var baseDir = (config.LocalFolderPath ?? "").Trim();
        if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir))
            throw new DirectoryNotFoundException("本地画廊根目录不存在");
        var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var cleanSub = (subPath ?? "").Trim().Replace('\\', '/').Trim('/');
        var target = string.IsNullOrEmpty(cleanSub)
            ? fullBase
            : Path.GetFullPath(Path.Combine(fullBase, cleanSub.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不允许越界访问画廊根目录之外的路径");
        return target;
    }

    private static string ResolveWebDavBaseUrl(GallerySourceConfig config)
    {
        var rawUrl = (config.WebDavUrl ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(rawUrl)) throw new ArgumentException("WebDAV 地址未配置");
        return rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? rawUrl
            : "http://" + rawUrl;
    }

    private static Uri BuildWebDavTargetUri(GallerySourceConfig config, string subPath, string? leafName, bool isFolder)
    {
        var baseUrl = ResolveWebDavBaseUrl(config);
        var baseSub = (config.WebDavPath ?? "").Trim().Replace('\\', '/').Trim('/');
        var extraSub = (subPath ?? "").Trim().Replace('\\', '/').Trim('/');
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(baseSub)) parts.Add(baseSub);
        if (!string.IsNullOrEmpty(extraSub)) parts.Add(extraSub);
        if (!string.IsNullOrEmpty(leafName)) parts.Add(leafName.Trim('/'));
        var combined = string.Join("/", parts);
        var url = string.IsNullOrEmpty(combined) ? $"{baseUrl}/" : $"{baseUrl}/{EncodeWebDavPath(combined)}";
        if (isFolder && !url.EndsWith('/')) url += "/";
        return new Uri(url);
    }

    private static string BuildFtpFullPath(GallerySourceConfig config, string subPath, string? leafName = null)
    {
        var baseDir = (config.FtpPath ?? "/").Trim().TrimEnd('/');
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(baseDir) && baseDir != "/") parts.Add(baseDir.Trim('/'));
        var cleanSub = (subPath ?? "").Trim().Replace('\\', '/').Trim('/');
        if (!string.IsNullOrEmpty(cleanSub)) parts.Add(cleanSub);
        if (!string.IsNullOrEmpty(leafName)) parts.Add(leafName.Trim('/'));
        return parts.Count == 0 ? "/" : "/" + string.Join("/", parts);
    }

    private static string BuildSmbSharePath(GallerySourceConfig config, string subPath, string? leafName = null)
    {
        var baseSub = (config.SmbPath ?? "").Trim().Replace('/', '\\').Trim('\\');
        var extraSub = (subPath ?? "").Trim().Replace('/', '\\').Trim('\\');
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(baseSub)) parts.Add(baseSub);
        if (!string.IsNullOrEmpty(extraSub)) parts.Add(extraSub);
        if (!string.IsNullOrEmpty(leafName)) parts.Add(leafName.Trim('\\', '/'));
        return string.Join("\\", parts);
    }

    public async Task CreateDirectoryAsync(
        GallerySourceConfig config,
        GallerySourceType source,
        string currentSubPath,
        string newFolderName,
        CancellationToken ct = default)
    {
        var name = ValidateSafeName(newFolderName);
        switch (source)
        {
            case GallerySourceType.LocalFolder:
            {
                var parent = ResolveLocalDir(config, currentSubPath);
                var target = Path.Combine(parent, name);
                if (Directory.Exists(target)) throw new IOException($"文件夹「{name}」已存在");
                Directory.CreateDirectory(target);
                break;
            }
            case GallerySourceType.Smb:
            {
                var shareName = (config.SmbShare ?? "").Trim().Trim('/', '\\');
                var smbPath = BuildSmbSharePath(config, currentSubPath, name);
                var client = await ConnectSmbClientAsync(config, ct);
                await Task.Run(() =>
                {
                    ISMBFileStore? store = null;
                    try
                    {
                        store = client.TreeConnect(shareName, out var ts);
                        if (store == null || ts != NTStatus.STATUS_SUCCESS)
                            throw new InvalidOperationException($"无法打开共享目录「{shareName}」({ts})");
                        var st = store.CreateFile(
                            out var handle, out _, smbPath,
                            AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE,
                            SMBLibrary.FileAttributes.Directory,
                            ShareAccess.Read | ShareAccess.Write,
                            CreateDisposition.FILE_CREATE,
                            CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT,
                            null);
                        if (st != NTStatus.STATUS_SUCCESS)
                            throw new InvalidOperationException($"SMB 创建文件夹失败 ({st})");
                        store.CloseFile(handle);
                    }
                    finally
                    {
                        try { store?.Disconnect(); } catch { }
                        try { client.Logoff(); } catch { }
                        try { client.Disconnect(); } catch { }
                    }
                }, ct);
                break;
            }
            case GallerySourceType.Ftp:
            {
                var fullRemote = BuildFtpFullPath(config, currentSubPath, name);
                await using var client = CreateFtpClient(config);
                await client.Connect(ct);
                var ok = await client.CreateDirectory(fullRemote, ct);
                if (!ok) throw new InvalidOperationException($"FTP 创建文件夹失败：{fullRemote}");
                break;
            }
            case GallerySourceType.WebDav:
            {
                var uri = BuildWebDavTargetUri(config, currentSubPath, name, isFolder: true);
                using var resp = await SendWebDavWithRedirectsAsync(
                    config,
                    (u, _) => new HttpRequestMessage(new HttpMethod("MKCOL"), u),
                    uri,
                    ct);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException($"WebDAV 创建文件夹失败 (HTTP {(int)resp.StatusCode})");
                break;
            }
            default:
                throw new NotSupportedException("当前画廊数据源不支持新建文件夹");
        }
    }

    public async Task RenameItemAsync(
        GallerySourceConfig config,
        GallerySourceType source,
        string itemPath,
        bool isFolder,
        string currentSubPath,
        string newName,
        CancellationToken ct = default)
    {
        var safeNewName = ValidateSafeName(newName);
        switch (source)
        {
            case GallerySourceType.LocalFolder:
            {
                var fullSource = isFolder
                    ? ResolveLocalDir(config, itemPath)
                    : Path.GetFullPath(itemPath);
                var parentDir = Path.GetDirectoryName(fullSource) ?? throw new InvalidOperationException("无法确定上级目录");
                var destPath = Path.Combine(parentDir, safeNewName);
                if (string.Equals(fullSource, destPath, StringComparison.OrdinalIgnoreCase)) return;
                if (isFolder)
                {
                    if (Directory.Exists(destPath)) throw new IOException($"目标文件夹「{safeNewName}」已存在");
                    Directory.Move(fullSource, destPath);
                }
                else
                {
                    if (File.Exists(destPath)) throw new IOException($"目标文件「{safeNewName}」已存在");
                    File.Move(fullSource, destPath);
                }
                break;
            }
            case GallerySourceType.Smb:
            {
                var srcSharePath = isFolder
                    ? BuildSmbSharePath(config, itemPath)
                    : (itemPath ?? "").Replace('/', '\\').TrimStart('\\');
                var dstSharePath = BuildSmbSharePath(config, currentSubPath, safeNewName);
                await SmbRenameOrMoveAsync(config, srcSharePath, dstSharePath, isFolder, ct);
                break;
            }
            case GallerySourceType.Ftp:
            {
                var srcRemote = isFolder ? BuildFtpFullPath(config, itemPath) : itemPath;
                var dstRemote = BuildFtpFullPath(config, currentSubPath, safeNewName);
                await using var client = CreateFtpClient(config);
                await client.Connect(ct);
                await client.Rename(srcRemote, dstRemote, ct);
                break;
            }
            case GallerySourceType.WebDav:
            {
                var srcUri = isFolder
                    ? BuildWebDavTargetUri(config, itemPath, null, isFolder: true)
                    : new Uri(itemPath);
                var dstUri = BuildWebDavTargetUri(config, currentSubPath, safeNewName, isFolder);
                await WebDavMoveAsync(config, srcUri, dstUri, ct);
                break;
            }
            default:
                throw new NotSupportedException("当前画廊数据源不支持重命名");
        }
    }

    public async Task MoveItemAsync(
        GallerySourceConfig config,
        GallerySourceType source,
        string itemPath,
        string leafName,
        bool isFolder,
        string targetSubPath,
        string? absoluteLocalDestDir = null,
        CancellationToken ct = default)
    {
        var safeLeaf = ValidateSafeName(leafName);
        switch (source)
        {
            case GallerySourceType.LocalFolder:
            {
                var fullSource = isFolder
                    ? ResolveLocalDir(config, itemPath)
                    : Path.GetFullPath(itemPath);
                var destDir = !string.IsNullOrWhiteSpace(absoluteLocalDestDir) && Directory.Exists(absoluteLocalDestDir)
                    ? Path.GetFullPath(absoluteLocalDestDir)
                    : ResolveLocalDir(config, targetSubPath);
                var destPath = Path.Combine(destDir, safeLeaf);
                if (string.Equals(fullSource, destPath, StringComparison.OrdinalIgnoreCase)) return;
                if (isFolder)
                {
                    if (destDir.StartsWith(fullSource, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("不能将文件夹移动到其自身子目录中");
                    if (Directory.Exists(destPath)) throw new IOException($"目标目录已存在「{safeLeaf}」");
                    Directory.Move(fullSource, destPath);
                }
                else
                {
                    if (File.Exists(destPath)) throw new IOException($"目标目录已存在同名文件「{safeLeaf}」");
                    File.Move(fullSource, destPath);
                }
                break;
            }
            case GallerySourceType.Smb:
            {
                var srcSharePath = isFolder
                    ? BuildSmbSharePath(config, itemPath)
                    : (itemPath ?? "").Replace('/', '\\').TrimStart('\\');
                var dstSharePath = BuildSmbSharePath(config, targetSubPath, safeLeaf);
                await SmbRenameOrMoveAsync(config, srcSharePath, dstSharePath, isFolder, ct);
                break;
            }
            case GallerySourceType.Ftp:
            {
                var srcRemote = isFolder ? BuildFtpFullPath(config, itemPath) : itemPath;
                var dstRemote = BuildFtpFullPath(config, targetSubPath, safeLeaf);
                await using var client = CreateFtpClient(config);
                await client.Connect(ct);
                await client.Rename(srcRemote, dstRemote, ct);
                break;
            }
            case GallerySourceType.WebDav:
            {
                var srcUri = isFolder
                    ? BuildWebDavTargetUri(config, itemPath, null, isFolder: true)
                    : new Uri(itemPath);
                var dstUri = BuildWebDavTargetUri(config, targetSubPath, safeLeaf, isFolder);
                await WebDavMoveAsync(config, srcUri, dstUri, ct);
                break;
            }
            default:
                throw new NotSupportedException("当前画廊数据源不支持移动操作");
        }
    }

    public async Task DeleteItemAsync(
        GallerySourceConfig config,
        GallerySourceType source,
        string itemPath,
        bool isFolder,
        CancellationToken ct = default)
    {
        switch (source)
        {
            case GallerySourceType.LocalFolder:
            {
                var fullSource = isFolder
                    ? ResolveLocalDir(config, itemPath)
                    : Path.GetFullPath(itemPath);
                if (isFolder)
                {
                    if (Directory.Exists(fullSource))
                        Directory.Delete(fullSource, recursive: true);
                }
                else
                {
                    if (File.Exists(fullSource))
                        File.Delete(fullSource);
                }
                break;
            }
            case GallerySourceType.Smb:
            {
                var shareName = (config.SmbShare ?? "").Trim().Trim('/', '\\');
                var smbPath = isFolder
                    ? BuildSmbSharePath(config, itemPath)
                    : (itemPath ?? "").Replace('/', '\\').TrimStart('\\');
                var client = await ConnectSmbClientAsync(config, ct);
                await Task.Run(() =>
                {
                    ISMBFileStore? store = null;
                    try
                    {
                        store = client.TreeConnect(shareName, out var ts);
                        if (store == null || ts != NTStatus.STATUS_SUCCESS)
                            throw new InvalidOperationException($"无法打开共享目录「{shareName}」({ts})");
                        SmbDeleteRecursive(store, smbPath, isFolder);
                    }
                    finally
                    {
                        try { store?.Disconnect(); } catch { }
                        try { client.Logoff(); } catch { }
                        try { client.Disconnect(); } catch { }
                    }
                }, ct);
                break;
            }
            case GallerySourceType.Ftp:
            {
                var fullRemote = isFolder ? BuildFtpFullPath(config, itemPath) : itemPath;
                await using var client = CreateFtpClient(config);
                await client.Connect(ct);
                if (isFolder) await client.DeleteDirectory(fullRemote, ct);
                else await client.DeleteFile(fullRemote, ct);
                break;
            }
            case GallerySourceType.WebDav:
            {
                var srcUri = isFolder
                    ? BuildWebDavTargetUri(config, itemPath, null, isFolder: true)
                    : new Uri(itemPath);
                using var resp = await SendWebDavWithRedirectsAsync(
                    config,
                    (u, _) => new HttpRequestMessage(HttpMethod.Delete, u),
                    srcUri,
                    ct);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException($"WebDAV 删除失败 (HTTP {(int)resp.StatusCode})");
                break;
            }
            default:
                throw new NotSupportedException("当前画廊数据源不支持删除操作");
        }
    }

    private async Task SmbRenameOrMoveAsync(
        GallerySourceConfig config,
        string srcSharePath,
        string dstSharePath,
        bool isFolder,
        CancellationToken ct)
    {
        var shareName = (config.SmbShare ?? "").Trim().Trim('/', '\\');
        var client = await ConnectSmbClientAsync(config, ct);
        await Task.Run(() =>
        {
            ISMBFileStore? store = null;
            try
            {
                store = client.TreeConnect(shareName, out var ts);
                if (store == null || ts != NTStatus.STATUS_SUCCESS)
                    throw new InvalidOperationException($"无法打开共享目录「{shareName}」({ts})");
                var opts = (isFolder ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE)
                           | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT;
                var st = store.CreateFile(
                    out var handle, out _, srcSharePath,
                    AccessMask.DELETE | AccessMask.SYNCHRONIZE,
                    isFolder ? SMBLibrary.FileAttributes.Directory : SMBLibrary.FileAttributes.Normal,
                    ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete,
                    CreateDisposition.FILE_OPEN,
                    opts,
                    null);
                if (st != NTStatus.STATUS_SUCCESS)
                    throw new InvalidOperationException($"SMB 打开目标失败 ({st})");
                try
                {
                    var renameInfo = new FileRenameInformationType2
                    {
                        ReplaceIfExists = false,
                        FileName = dstSharePath
                    };
                    var setSt = store.SetFileInformation(handle, renameInfo);
                    if (setSt != NTStatus.STATUS_SUCCESS)
                        throw new InvalidOperationException($"SMB 重命名/移动失败 ({setSt})");
                }
                finally
                {
                    store.CloseFile(handle);
                }
            }
            finally
            {
                try { store?.Disconnect(); } catch { }
                try { client.Logoff(); } catch { }
                try { client.Disconnect(); } catch { }
            }
        }, ct);
    }

    private static void SmbDeleteRecursive(ISMBFileStore store, string smbPath, bool isFolder)
    {
        if (isFolder)
        {
            var qOpen = store.CreateFile(
                out var dHandle, out _, smbPath,
                AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE,
                SMBLibrary.FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete,
                CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT,
                null);
            if (qOpen == NTStatus.STATUS_SUCCESS)
            {
                var children = new List<(string Name, bool IsDir)>();
                try
                {
                    var qSt = store.QueryDirectory(out var list, dHandle, "*", FileInformationClass.FileDirectoryInformation);
                    if (qSt == NTStatus.STATUS_SUCCESS || qSt == NTStatus.STATUS_NO_MORE_FILES)
                    {
                        foreach (var info in list.OfType<FileDirectoryInformation>())
                        {
                            if (string.IsNullOrEmpty(info.FileName) || info.FileName == "." || info.FileName == "..") continue;
                            children.Add((info.FileName, (info.FileAttributes & SMBLibrary.FileAttributes.Directory) != 0));
                        }
                    }
                }
                finally { store.CloseFile(dHandle); }

                foreach (var child in children)
                {
                    var childPath = string.IsNullOrEmpty(smbPath) ? child.Name : $"{smbPath}\\{child.Name}";
                    SmbDeleteRecursive(store, childPath, child.IsDir);
                }
            }
        }

        var opts = (isFolder ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE)
                   | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT;
        var st = store.CreateFile(
            out var handle, out _, smbPath,
            AccessMask.DELETE | AccessMask.SYNCHRONIZE,
            isFolder ? SMBLibrary.FileAttributes.Directory : SMBLibrary.FileAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete,
            CreateDisposition.FILE_OPEN,
            opts,
            null);
        if (st != NTStatus.STATUS_SUCCESS)
            throw new InvalidOperationException($"SMB 删除打开失败 ({st})");
        try
        {
            var delSt = store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
            if (delSt != NTStatus.STATUS_SUCCESS)
                throw new InvalidOperationException($"SMB 删除失败 ({delSt})");
        }
        finally
        {
            store.CloseFile(handle);
        }
    }

    private async Task WebDavMoveAsync(GallerySourceConfig config, Uri srcUri, Uri dstUri, CancellationToken ct)
    {
        using var resp = await SendWebDavWithRedirectsAsync(
            config,
            (u, _) =>
            {
                var r = new HttpRequestMessage(new HttpMethod("MOVE"), u);
                r.Headers.TryAddWithoutValidation("Destination", dstUri.AbsoluteUri);
                r.Headers.TryAddWithoutValidation("Overwrite", "F");
                return r;
            },
            srcUri,
            ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"WebDAV 移动/重命名失败 (HTTP {(int)resp.StatusCode})");
    }
}
