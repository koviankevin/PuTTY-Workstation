"""Check the native caret with real loopback SSH and synthetic IME events."""
from caption_test import *


class GUIThreadInfo(c.Structure):
    _fields_ = [('size', D), ('flags', D)] + [
        (k, H) for k in ('active', 'focus', 'capture', 'menu', 'move', 'caret')
    ] + [('box', wt.RECT)]


def measure(main, child, fixture):
    private()
    tid = api(U, 'GetWindowThreadProcessId', D, H, H)(child, None)
    get_info = api(U, 'GetGUIThreadInfo', I, D, c.POINTER(GUIThreadInfo))
    set_focus = api(U, 'SetFocus', H, H)
    attach = api(U, 'AttachThreadInput', I, D, D, I)
    me = api(K, 'GetCurrentThreadId', D)()
    stream = next(ch for ch in fixture.t._channels.values() if ch.active)

    def info():
        gui = GUIThreadInfo()
        gui.size = c.sizeof(gui)
        ok(get_info(tid, c.byref(gui)))
        return gui

    def position():
        gui = info()
        assert gui.focus == gui.caret == child, 'terminal lost keyboard focus or caret'
        return gui.box.left, gui.box.top

    def locate(row, col):
        # Confirm that PuTTY processed the new cursor before sampling Windows.
        reply = f'\x1b[{row};{col}R'.encode()
        start = len(fixture.received)
        stream.sendall(f'\x1b[{row};{col}H\x1b[6n'.encode())
        wait(lambda: reply in fixture.received[start:], 4, 'cursor position report')
        time.sleep(.2)
        point = position()
        print('remote', row, col, 'caret', point)
        return point

    ok(attach(me, tid, 1))
    try:
        set_focus(child)
        wait(lambda: info().caret == child)
        x, y = locate(1, 1)
        box = info().box
        width, height = box.right - box.left, box.bottom - box.top
        assert width > 0 and height > 0
        assert locate(1, 2) == (x + width, y), 'caret missed a single column'
        anchor = locate(8, 24)
        assert anchor == (x + 23 * width, y + 7 * height), 'caret missed a row change'
        print('PASS embedded focus and cursor tracking')

        msg(child, 0x10d)             # WM_IME_STARTCOMPOSITION
        msg(child, 0x282, 5, 1)       # IMN_OPENCANDIDATE, list 0
        assert locate(2, 3) == anchor, 'remote redraw moved the composition'
        msg(child, 0x10e)             # WM_IME_ENDCOMPOSITION
        assert position() == (x + 2 * width, y + height), 'stale caret after composition'

        msg(child, 0x10d)
        msg(child, 0x282, 5, 4)       # list 2
        assert msg(child, 0x8000 + 23, 3, 1)  # zoom in
        zoomed = locate(4, 5)
        msg(child, 0x10e)
        assert zoomed == locate(2, 3), 'zoom did not preserve the input cell'
        assert msg(child, 0x8000 + 23, 3, 0)  # reset zoom

        msg(child, 0x10d)
        set_focus(main)
        wait(lambda: info().focus != child)
        set_focus(child)
        wait(lambda: info().caret == child)
        assert locate(3, 4) == (x + 3 * width, y + 2 * height), 'stale anchor after blur'
        print('PASS composition, redraw, end, zoom and focus recovery')

        start = len(fixture.received)
        for ch in '中文':
            msg(child, 0x102, ord(ch), 1)  # Unicode WM_CHAR, not a real IME commit
        wait(lambda: len(fixture.received) >= start + 6)
        assert fixture.received[start:] == '中文'.encode()
        print('PASS Unicode text received once over SSH')
    finally:
        ok(attach(me, tid, 0))


if __name__ == '__main__':
    connected(CORE, measure)
