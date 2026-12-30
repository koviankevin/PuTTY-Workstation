"""Verify observed connection phases using only disposable loopback listeners."""
from isolation_test import *


def error_window(app, stage):
    # EnumDesktopWindows can see a dialog before Windows sets its caption.
    title = wait(lambda: next((txt(w) for w in app.windows()
                               if cls(w) == '#32770'), None),
                 12, 'connection error caption')
    assert stage in title, (stage, title)
    print('PASS', stage)


def phase(hwnd):
    return api(U, 'GetPropW', H, H, S)(hwnd, 'PuTTY.Workstation.Stage')


if __name__ == '__main__':
    os.environ.pop('PW_RETRY', None)
    os.environ['PW_AGENT'] = '0'
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        port = str(listener.getsockname()[1])
        with App(CORE, '-ws', '127.0.0.1', port, 'fixture', '0', '0') as app:
            error_window(app, 'TCP')
        listener.listen(1)
        listener.settimeout(10)
        with App(CORE, '-ws', '127.0.0.1', port, 'fixture', '0', '0') as app:
            conn, _ = listener.accept()
            with conn:
                hwnd = app.window('PuTTY')
                wait(lambda: phase(hwnd) == 3, 4, 'handshake stage')
            error_window(app, '握手')
    f = Fixture()
    try:
        with App(CORE, '-ws', '127.0.0.1', str(f.port), 'fixture', '0', '0') as app:
            hwnd = connect(app, f)
            wait(lambda: phase(hwnd) == 7, 5, 'ready stage')
            exchange(f, hwnd)
            print('PASS ready and sending')
    finally:
        f.close()
