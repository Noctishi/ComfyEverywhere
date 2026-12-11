"""
ComfyEverywhere Companion Read-Only FTP Server (Example Template)
Serves your ComfyUI output directory to ComfyEverywhere's remote FTP Gallery.
Supports both direct LAN access and public FRP (NAT traversal) passive mode.

Install dependency:
    pip install pyftpdlib
"""

import logging
import os
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler
from pyftpdlib.servers import ThreadedFTPServer

# --- Configure these values for your own PC ---
ROOT_DIR = r"E:\ComfyUI\output"      # Path to your ComfyUI output directory
LISTEN_HOST = "0.0.0.0"
LISTEN_PORT = 2121
FRP_PUBLIC_IP = "YOUR_FRP_SERVER_IP" # Set to your FRP node IP, or None for LAN-only
PASSIVE_PORTS = [12122]              # Map this port 1:1 on FRP if using public internet
FTP_USER = "comfy"
FTP_PASS = "CHANGE_ME_STRONG_PASS"
# ----------------------------------------------


class SmartFrpFTPHandler(FTPHandler):
    def on_connect(self):
        if FRP_PUBLIC_IP and FRP_PUBLIC_IP != "YOUR_FRP_SERVER_IP" and self.remote_ip in ("127.0.0.1", "::1"):
            self.masquerade_address = FRP_PUBLIC_IP
        else:
            self.masquerade_address = None


def main():
    os.makedirs(ROOT_DIR, exist_ok=True)
    logging.basicConfig(level=logging.INFO, format="%(asctime)s [%(levelname)s] %(message)s")

    authorizer = DummyAuthorizer()
    # Read-only permissions ("elr") keep your server output folder safe
    authorizer.add_user(FTP_USER, FTP_PASS, ROOT_DIR, perm="elr")

    handler = SmartFrpFTPHandler
    handler.authorizer = authorizer
    handler.passive_ports = PASSIVE_PORTS
    handler.permit_foreign_addresses = True
    handler.encoding = "utf-8"
    handler.banner = "ComfyFlow Remote Gallery FTP Ready."

    server = ThreadedFTPServer((LISTEN_HOST, LISTEN_PORT), handler)
    server.max_cons = 64
    server.max_cons_per_ip = 16
    logging.info("Serving %s on %s:%s", ROOT_DIR, LISTEN_HOST, LISTEN_PORT)
    server.serve_forever()


if __name__ == "__main__":
    main()
