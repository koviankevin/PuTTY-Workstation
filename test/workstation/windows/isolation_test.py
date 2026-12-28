"""Stop one disposable loopback terminal and check the other stays connected."""
from arrow_test import *
import shutil
from tempfile import TemporaryDirectory


def connect(app, server):
    dlg = app.window('PuTTYHostKeyDialog', 20)
    time.sleep(.2)
    message = ' '.join(txt(x) for x in enum(dlg))
    assert fp in message and '127.0.0.1' in message
    ok(api(U, 'PostMessageW', I, H, D, L, L)(dlg, 0x111, 1000, 0))
    assert server.ready.wait(6)
    return app.window('PuTTY')


def exchange(server, hwnd):
    stream = next(ch for ch in server.t._channels.values() if ch.active)
    stream.sendall(b'isolated SSH\r\n')
    previous = len(server.received)
    arrow(hwnd, 37, 0x4b, True)
    wait(lambda: len(server.received) > previous, 5, 'arrow')
    assert server.received[previous:] == b'\x1b[1;2D'


if __name__ == '__main__':
    os.environ.pop('PW_LEGACY_ARROWS', None)
    one, two = Fixture(), Fixture()
    try:
        with TemporaryDirectory(prefix='單檔 SSH ', dir=ROOT/'qa') as temp:
            exe = Path(temp)/CORE.name
            shutil.copyfile(CORE, exe)
            with App(exe, '-ws', '127.0.0.1', str(one.port), 'fixture', '0', '0') as first:
                first_window = connect(first, one)
                with App(exe, '-ws', '127.0.0.1', str(two.port), 'fixture', '0', '0') as second:
                    second_window = connect(second, two)
                    assert first.p.pid != second.p.pid
                    exchange(one, first_window)
                    exchange(two, second_window)
                # App.__exit__ terminates only the process this fixture created.
                wait(lambda: not two.t.is_active(), 5, 'second disconnected')
                assert not first.done() and one.t.is_active()
                exchange(one, first_window)
                assert one.auth == 1 and list(Path(temp).iterdir()) == [exe]
                print('PASS single EXE, separate processes and uninterrupted SSH after peer exit')
    finally:
        one.close()
        two.close()
