// Installed at document start, before ComfyUI prefetches the node catalogue.
(function (profile, base, enabled) {
    if (window !== top || window.ceMobileCache) return
    const original = window.fetch.bind(window)
    const urls = [base + '/api/object_info', base + '/object_info']
    const dbName = 'ce-faststart-1:' + profile + ':' + base
    let dbPromise, revision = '', message = '等待工作台读取节点', refresh
    let queue = Promise.resolve(), checking = false, cleared = false
    const serial = fn => {
        const task = queue.then(fn)
        queue = task.catch(() => {})
        return task
    }

    function database() {
        if (!dbPromise) dbPromise = new Promise((resolve, reject) => {
            const open = indexedDB.open(dbName, 1)
            open.onupgradeneeded = () => {
                open.result.createObjectStore('nodes')
                open.result.createObjectStore('meta')
            }
            open.onerror = open.onblocked = () => reject(Error('database unavailable'))
            open.onsuccess = () => resolve(open.result)
        })
        return dbPromise
    }

    async function transaction(write, work) {
        const db = await database()
        return new Promise((resolve, reject) => {
            const tx = db.transaction(['nodes', 'meta'], write ? 'readwrite' : 'readonly')
            tx.onabort = () => reject(tx.error || Error('aborted'))
            let result
            tx.oncomplete = () => resolve(result?.result)
            try { result = work(tx.objectStore('nodes'), tx.objectStore('meta')) }
            catch (error) { tx.abort(); reject(error) }
        })
    }

    async function catalogue(request) {
        if (!enabled) return original(request)
        const snapshot = await transaction(false, (_, meta) => meta.get('snapshot'))
        const prior = snapshot?.revision
        const headers = new Headers(request.headers)
        headers.set('X-CE-Mobile', '1')
        if (prior) headers.set('X-CE-Revision', prior)
        const r = await original(request, { headers, cache: 'no-store', redirect: 'error' })
        const next = r.headers.get('X-CE-Revision')
        const count = Number(r.headers.get('X-CE-Nodes'))
        const parent = r.headers.get('X-CE-Delta')
        if (!/^[a-f0-9]{32}$/.test(next || '') || !Number.isInteger(count) || count < 1) {
            if (parent || r.status === 304) throw Error('incomplete response')
            revision = ''
            message = '已使用原始接口，请检查插件版本和连接方式'
            return r
        }
        if (r.status === 304) {
            if (prior !== next) throw Error('revision mismatch')
            message = '命中手机缓存 · ' + count + ' 个节点'
        } else {
            if (!r.ok || (parent && parent !== prior)) throw Error('invalid response')
            const text = await r.text()
            const data = JSON.parse(text)
            const names = Object.keys(data)
            // Numeric keys preserve ComfyUI's original node order across cold starts.
            const order = parent ? snapshot.order : names
            const keys = new Map(order.map((name, i) => [name, i]))
            if (keys.size !== count) throw Error('incomplete snapshot')
            await transaction(true, (nodes, meta) => {
                if (!parent) nodes.clear()
                for (const name of names) {
                    if (!keys.has(name) || !data[name] || typeof data[name] !== 'object') throw Error('invalid node')
                    nodes.put(JSON.stringify(name) + ':' + JSON.stringify(data[name]), keys.get(name))
                }
                meta.put({revision: next, order}, 'snapshot')
            })
            message = parent ? '增量同步 · 更新 ' + names.length + ' 个节点' : '已缓存 ' + count + ' 个节点'
            if (!parent) {
                revision = next
                cleared = false
                return new Response(text, {headers: {'Content-Type': 'application/json'}})
            }
        }
        const records = await transaction(false, nodes => nodes.getAll())
        if (records.length !== count) {
            await clear()
            throw Error('missing records')
        }
        revision = next
        cleared = false
        return new Response('{' + records.join(',') + '}', { headers: {'Content-Type': 'application/json'} })
    }

    window.fetch = function (input, init) {
        if (!enabled) return original(input, init)
        let req
        try {
            const url = new URL(input instanceof Request ? input.url : input, location.href)
            if (!urls.includes(url.href) || url.origin !== location.origin) return original(input, init)
            if ((init?.method || input?.method || 'GET').toUpperCase() !== 'GET') return original(input, init)
            req = new Request(input, init)
            if (req.mode === 'no-cors' || document.cookie ||
                !['', 'default'].includes(req.headers.get('Comfy-User') || '') ||
                ['authorization','x-api-key','range','if-none-match'].some(k => req.headers.has(k))) return original(req)
        } catch { return original(input, init) }
        return serial(async () => {
            try { return await catalogue(req) }
            catch (error) {
                if (req.signal.aborted) throw error
                revision = ''
                message = '缓存不可用，已回退到原始接口'
                return original(req)
            }
        })
    }

    async function clear() {
        await transaction(true, (nodes, meta) => { nodes.clear(); meta.clear() })
        revision = ''
        cleared = true
        message = '已清空此服务器的手机缓存'
    }

    async function check(manual) {
        if (!enabled || checking || (!manual && (document.hidden || cleared || !revision))) return
        if (!refresh) {
            if (manual) message = '请安装 FastStart 1.2.0 并刷新工作台'
            return
        }
        checking = true
        try {
            const r = await original(base + '/api/ce-faststart/mobile', {
                headers: {'X-CE-Mobile': '1'}, cache: 'no-store', redirect: 'error'
            })
            if (!r.ok) throw Error('unavailable')
            const state = await r.json()
            if (!state.enabled) { message = '后端缓存已暂停'; return }
            if (manual || state.changed || state.revision !== revision) {
                if (!cleared || manual) await refresh()
            }
        } catch { message = '同步失败，请检查后端连接和插件' }
        finally { checking = false }
    }

    window.ceMobileCache = {
        attach(fn) { refresh = fn },
        command(action) {
            if (action === 'clear') serial(clear).catch(() => { message = '手机缓存清理失败' })
            if (action === 'sync') check(true)
            if (action === 'resume') check(false)
            if (action === 'off') enabled = false
            if (action === 'on') {
                enabled = true
                if (refresh && !cleared) check(true)
            }
            return checking ? '正在同步节点…' : message
        }
    }
    setInterval(() => check(false), 12000)
    document.addEventListener('visibilitychange', () => check(false))
})
