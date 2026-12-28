"""A PostgreSQL proxy that counts what its client sends and fails at a chosen statement.

A step is what the client ends with a Sync, or one simple Query: BEGIN, a statement, COMMIT. Steps are counted over every connection since arm(), in the
order sent, so a run against the same database state has the same numbers, and a fault at step k is always at the same statement.
"""
import socket
import struct
import threading
import time

STARTUP = 196608
SEND, DROP, LOSE = range(3)


class Proxy:
    def __init__(self, target, port=6432):
        self.target, self.port = target, port
        self.lock = threading.Lock()
        self.arm()
        listener = socket.create_server(("127.0.0.1", port), backlog=16)
        threading.Thread(target=self._accept, args=(listener,), daemon=True).start()

    def arm(self, at=None, fault=None):
        """Start counting again. fault(proxy connection, sql) runs before step `at` is sent. It returns SEND, DROP (the step is never sent), or LOSE (it is sent, and the answer is lost)."""
        with self.lock:
            self.steps, self.at, self.fault, self.fired = [], at, fault, None

    def _accept(self, listener):
        while True:
            client, _ = listener.accept()
            threading.Thread(target=self._serve, args=(client,), daemon=True).start()

    def _serve(self, client):
        try:
            server = socket.create_connection(self.target, timeout=10)
            server.settimeout(None)
        except OSError:
            client.close()
            return
        Connection(self, client, server).run()


class Connection:
    def __init__(self, proxy, client, server):
        self.proxy, self.client, self.server, self.pid = proxy, client, server, None

    def cut_client(self):
        try:
            self.client.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass

    @staticmethod
    def _read(s, n):
        data = b""
        while len(data) < n:
            chunk = s.recv(n - len(data))
            if not chunk:
                raise ConnectionError
            data += chunk
        return data

    def _back(self):
        """Server to client, reading messages only until the backend's process ID is known."""
        try:
            while self.pid is None:
                kind = self._read(self.server, 1)
                size = self._read(self.server, 4)
                body = self._read(self.server, struct.unpack("!I", size)[0] - 4)
                if kind == b"K":
                    self.pid = struct.unpack("!I", body[:4])[0]
                self.client.sendall(kind + size + body)
            while chunk := self.server.recv(65536):
                self.client.sendall(chunk)
        except (OSError, ConnectionError):
            pass
        self.cut_client()

    def run(self):
        try:
            while True:  # encryption requests come before the startup message, and this server refuses both with one byte
                size = self._read(self.client, 4)
                body = self._read(self.client, struct.unpack("!I", size)[0] - 4)
                self.server.sendall(size + body)
                if struct.unpack("!I", body[:4])[0] == STARTUP:
                    break
                self.client.sendall(self._read(self.server, 1))
            threading.Thread(target=self._back, daemon=True).start()
            pending, sql = b"", []
            while True:
                kind = self._read(self.client, 1)
                size = self._read(self.client, 4)
                body = self._read(self.client, struct.unpack("!I", size)[0] - 4)
                pending += kind + size + body
                if kind == b"P":
                    sql.append(body.split(b"\0")[1].decode())
                elif kind == b"Q":
                    sql.append(body.rstrip(b"\0").decode())
                if kind in (b"Q", b"S", b"X", b"p"):
                    action = self._step("; ".join(sql)) if sql else SEND
                    if action == DROP:
                        return
                    if action == LOSE:
                        self.cut_client()
                    self.server.sendall(pending)
                    if action == LOSE:
                        return
                    pending, sql = b"", []
        except (OSError, ConnectionError):
            pass
        finally:
            self.cut_client()
            try:
                self.server.shutdown(socket.SHUT_WR)  # the server reads what was sent, then the end
            except OSError:
                pass

    def _step(self, sql):
        proxy = self.proxy
        with proxy.lock:
            proxy.steps.append(sql)
            hit = proxy.fault if len(proxy.steps) == proxy.at else None
            if hit:
                proxy.fired = sql
        return hit(self, sql) if hit else SEND
