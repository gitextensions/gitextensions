import base64
import hmac
import json
import os
import ssl
import subprocess
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

root, readiness, observations, certificate, key = map(Path, sys.argv[1:])
expected = b"Basic " + base64.b64encode(("fixture-user:" + os.environ["GITEXTENSIONS_AUTH_FIXTURE_TOKEN"]).encode("ascii"))


class GitHandler(BaseHTTPRequestHandler):
    def do_GET(self):
        self.respond()

    def do_POST(self):
        self.respond()

    def log_message(self, fmt, *args):
        pass

    def respond(self):
        authorization = self.headers.get("Authorization", "").encode("ascii", "replace")
        authorized = hmac.compare_digest(authorization, expected)
        with observations.open("a", encoding="utf-8") as log:
            log.write(json.dumps({"method": self.command, "authorized": authorized}) + "\n")
        if not authorized:
            self.send_response(401)
            self.send_header("WWW-Authenticate", 'Basic realm="Disposable Git fixture"')
            self.send_header("Content-Length", "0")
            self.end_headers()
            return

        path, _, query = self.path.partition("?")
        length = int(self.headers.get("Content-Length", "0"))
        environment = dict(
            os.environ, GIT_PROJECT_ROOT=str(root), GIT_HTTP_EXPORT_ALL="1",
            PATH_INFO=path, QUERY_STRING=query, REQUEST_METHOD=self.command,
            CONTENT_TYPE=self.headers.get("Content-Type", ""), CONTENT_LENGTH=str(length),
            HTTP_GIT_PROTOCOL=self.headers.get("Git-Protocol", ""), REMOTE_USER="fixture-user",
        )
        response = subprocess.run(
            ["git", "http-backend"], env=environment, input=self.rfile.read(length),
            stdout=subprocess.PIPE, check=True, timeout=20,
        ).stdout
        header, payload = response.split(b"\r\n\r\n", 1)
        status = 200
        headers = []
        for line in header.split(b"\r\n"):
            name, value = line.decode("ascii").split(": ", 1)
            if name.lower() == "status":
                status = int(value.split(maxsplit=1)[0])
            else:
                headers.append((name, value))
        self.send_response(status)
        for name, value in headers:
            self.send_header(name, value)
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)


with ThreadingHTTPServer(("127.0.0.1", 0), GitHandler) as server:
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain(certificate, key)
    server.socket = tls.wrap_socket(server.socket, server_side=True)
    readiness.write_text(str(server.server_port), encoding="ascii")
    server.serve_forever()
