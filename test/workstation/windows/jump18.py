"""Two loopback-only jump servers. The destination is fixed by the test."""
from arrow_test import *

class Bridge(Fixture):
    def __init__(self,target):
        self.target=target
        super().__init__()
    def check_channel_direct_tcpip_request(self,cid,origin,destination):
        if destination!=('127.0.0.1',self.target.port):
            self.fail=repr(destination)
            return p.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED
        return p.OPEN_SUCCEEDED
    def run(self):
        try:
            cli,addr=self.sock.accept()
            assert addr[0]=='127.0.0.1'
            self.t=t=p.Transport(cli)
            t.add_server_key(key)
            t.start_server(server=self)
            channel=t.accept(15)
            assert channel
            peer=socket.create_connection(('127.0.0.1',self.target.port),5)
            self.ready.set()
            def relay(a,b):
                try:
                    while True:
                        chunk=a.recv(65536)
                        if not chunk:break
                        b.sendall(chunk)
                except (OSError,EOFError):pass
                finally:b.close()
            threading.Thread(target=relay,args=(channel,peer),daemon=True).start()
            relay(peer,channel)
        except Exception as e:self.fail=repr(e)

def jumps():
    end=Fixture()
    near=Bridge(end)
    far=Bridge(near)
    try:
        for i,h in enumerate((near,far),1):
            os.environ['PW_HOP'+str(i)]='127.0.0.1|%d|fixture|0'%h.port
        with App(ROOT/'qa/build/putty.exe','-ws','127.0.0.1',str(end.port),'fixture','0','0') as app:
            for h in [far,near,end]:
                dlg=app.window('PuTTYHostKeyDialog',10)
                time.sleep(.15)
                info=' '.join(txt(x) for x in enum(dlg))
                assert fp in info and '127.0.0.1' in info and str(h.port) in info,info
                ok(api(U,'PostMessageW',I,H,D,L,L)(dlg,0x111,1000,0))
                assert h.ready.wait(7),h.fail
                print("PASS verified hop",h.port)
            arrow(app.window('PuTTY'),37,75,True)
            wait(lambda:b'\x1b[1;2D' in end.received,2,'shift left over two hops')
            assert all(h.auth==1 for h in (end,near,far)) and not near.commands and not far.commands
            print("PASS actual two-hop SSH and remote Shift+Left")
    finally:
        for h in (end,near,far):
            if h.fail:print(h.fail)
            h.close()

if __name__=='__main__':jumps()
