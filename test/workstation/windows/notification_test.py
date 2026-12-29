"""Exercise the release shortcut on a private desktop with loopback SSH."""
from caption_test import *


def notify_check(main, child, fixture):
    private()
    owner = pid(main)
    menu = api(U, 'GetSystemMenu', H, H, I)(main, 0)
    state = api(U, 'GetMenuState', D, H, D, D)
    assert menu and state(menu, 0x6a00, 0) != 0xffffffff
    assert state(menu, 0x6a10, 0) == 0xffffffff
    print('PASS system menu retains management without a direct inbox entry')

    stream = next(ch for ch in fixture.t._channels.values() if ch.active)
    stream.sendall(b'\x07')
    time.sleep(.4)
    assert not txt(main).startswith('●')
    print('PASS default site bell notifications remain disabled')

    def inbox():
        return next((h for h in enum() if pid(h) == owner and
                     cls(h).startswith('HwndWrapper') and txt(h) == '通知中心'), None)

    start = len(fixture.received)
    for _ in range(2):
        arrow(child, ord('J'), 36, True, True)
        panel = wait(inbox, 6, 'open inbox')
        ok(post(panel, 16, 0, 0))
        wait(lambda: panel not in enum(), 4, 'close inbox')
    assert len(fixture.received) == start
    print('PASS Ctrl+Shift+J opens twice without sending input over SSH')


if __name__ == '__main__':
    connected(CORE, notify_check)
