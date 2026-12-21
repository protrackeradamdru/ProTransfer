# Practice server: port 2140. The first try at sending or fetching each file is cut off with 425 (passing),
# names starting "deny" always get 550 (lasting).
import sys, time
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler
from pyftpdlib.servers import FTPServer

seen = set()
class H(FTPHandler):
    def _first(self, kind, path):
        key = (kind, path)
        if key in seen: return False
        seen.add(key); return True
    def ftp_STOR(self, file, mode='w'):
        name = file.rsplit('/', 1)[-1]
        if name.startswith('deny'): return self.respond('550 Not allowed.')
        if name.startswith('cut') and self._first('stor', file): return self.respond('425 Error writing to socket: ECONNABORTED - Connection aborted')
        return super().ftp_STOR(file, mode)
    def ftp_RETR(self, file):
        name = file.rsplit('/', 1)[-1]
        if name.startswith('deny'): return self.respond('550 Not allowed.')
        if name.startswith('cut') and self._first('retr', file): return self.respond('425 Error writing to socket: ECONNABORTED - Connection aborted')
        return super().ftp_RETR(file)

auth = DummyAuthorizer(); auth.add_user('tester', 'practice', '/home/claude/pyftp/root', perm='elradfmwMT')
H.authorizer = auth; H.passive_ports = range(41000, 41100); H.permit_foreign_addresses = True
FTPServer(('127.0.0.1', 2140), H).serve_forever()
