"""Linux filesystem tests for the code embedded in the remote copy channel."""
import base64
import hashlib
import io
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unicodedata
import unittest
from unittest.mock import patch

# The production channel appends this module to ws-pane.py. Run just the
# worker with the same imports and a deterministic, isolated pane map.
worker = Path(__file__).resolve().parents[3] / 'ssh' / 'ws-copy.py'
scope = dict(vars(), __name__='copy_test')
exec(compile(worker.read_bytes(), str(worker), 'exec'), scope)
CopyStop = scope['CopyStop']


class Job(scope['RemoteCopy']):
    def progress(self, phase, force=False):
        if getattr(self, 'cancel', None) == phase and (phase == 'scan' or self.sent >= 1048576):
            raise CopyStop('cancel')


def path(p):
    return os.fsencode(p)


def roots(*files):
    return [(path(p), 'd' if p.is_dir() else str(p.stat().st_size)) for p in files]


class Copies(unittest.TestCase):
    def setUp(self):
        local = tempfile.TemporaryDirectory()
        self.addCleanup(local.cleanup)
        self.a, self.b, self.c = [Path(local.name) / name for name in 'abc']
        for folder in self.a, self.b, self.c:
            folder.mkdir()
            (folder/'item.txt').write_text(folder.name)
        self.out = path(self.b)

    def test_mixed(self):
        tree = self.a/"'$(example) 中文 資料"
        tree.mkdir()
        (tree/'empty').mkdir()
        (tree/'.hidden').touch()
        (tree/'script').write_text('abc')
        (tree/'script').chmod(0o755)
        (tree/'link').symlink_to(tree)
        os.mkfifo(tree/'pipe')
        job = Job()
        job.prepare(self.out, roots(tree, self.a/'item.txt', self.c/'item.txt', self.b/'item.txt'), 'rename')
        job.execute()
        self.assertEqual((job.done, job.renamed, job.skipped), (6, 2, 3))
        self.assertEqual((self.b/'item (2).txt').read_text(), 'a')
        self.assertEqual((self.b/'item (3).txt').read_text(), 'c')
        self.assertEqual((self.b/'item.txt').read_text(), 'b')
        new = self.b/tree.name
        self.assertTrue((new/'empty').is_dir())
        self.assertEqual((new/'.hidden').stat().st_size, 0)
        self.assertEqual((new/'script').stat().st_mode & 0o777, 0o700)
        self.assertFalse((new/'link').is_symlink())
        self.assertFalse((new/'pipe').exists())

    def test_same_name_directories(self):
        x, y = self.a/'dir', self.b/'dir'
        x.mkdir()
        y.mkdir()
        (y/'keep').touch()
        for policy in ('skip', 'replace', 'rename'):
            job = Job()
            job.prepare(self.out, roots(x), policy)
            job.execute()
            self.assertEqual(job.skipped, int(policy != 'rename'))
            self.assertTrue((y/'keep').exists())
        self.assertTrue((self.b/'dir (2)').is_dir())

    def test_smart_merge(self):
        x, y = self.a/'nested', self.b/'nested'
        for folder in x, y:
            folder.mkdir()
            (folder/'same.txt').write_text('unchanged')
            (folder/'changed.txt').write_text(folder.parent.name)
        (x/'new').mkdir()
        (y/'keep').touch()
        (y/'link').symlink_to(self.c)
        (x/'link').mkdir()
        job = Job()
        job.prepare(self.out, roots(x), 'smart')
        job.execute()
        self.assertEqual(job.skipped, 1)
        self.assertEqual(job.renamed, 2)
        self.assertEqual((y/'changed.txt').read_text(), 'b')
        self.assertEqual((y/'changed (2).txt').read_text(), 'a')
        self.assertTrue((y/'keep').exists() and (y/'new').is_dir())
        self.assertFalse((y/'same (2).txt').exists())
        self.assertTrue((y/'link').is_symlink() and (y/'link (2)').is_dir())
        again = Job()
        again.prepare(path(y), roots(x/'changed.txt'), 'smart')
        again.execute()
        self.assertEqual(again.skipped, 1)
        self.assertFalse((y/'changed (3).txt').exists())

    def test_smart_cancel_no_writes(self):
        for folder in self.a, self.b:
            (folder/'item.txt').write_bytes(b'1'*2097152)
        job = Job()
        job.cancel = 'scan'
        with self.assertRaisesRegex(CopyStop, 'cancel'):
            job.prepare(self.out, roots(self.a/'item.txt'), 'smart')
        self.assertEqual(list(self.b.iterdir()), [self.b/'item.txt'])

    def test_replace_preserves_selected_sources(self):
        for paths in ((self.a/'item.txt', self.b/'item.txt'), (self.a/'item.txt',)):
            job = Job()
            job.prepare(self.out, roots(*paths), 'replace')
            job.execute()
            self.assertEqual((self.a/'item.txt').read_text(), 'a')
            self.assertEqual((self.b/'item.txt').read_text(), 'b' if len(paths) == 2 else 'a')

    def test_refuse_recursive(self):
        for dest in (self.a, self.a/'sub'):
            dest.mkdir(exist_ok=True)
            with self.assertRaisesRegex(CopyStop, 'recursive'):
                Job().prepare(path(dest), roots(self.a), 'rename')

    def test_cancel(self):
        first = self.a/'first'
        first.write_text('done')
        (self.a/'item.txt').write_bytes(b'z' * 2097152)
        for phase in ('scan', 'copy'):
            job = Job()
            job.cancel = phase
            with self.assertRaisesRegex(CopyStop, 'cancel'):
                job.prepare(self.out, roots(first, self.a/'item.txt'), 'replace')
                job.execute()
            self.assertEqual((self.b/'item.txt').read_text(), 'b')
            self.assertEqual(list(self.b.glob('*.part')), [])
            self.assertEqual((self.b/'first').exists(), phase == 'copy')
        self.assertEqual((self.b/'first').read_text(), 'done')

    def test_changed_before_commit(self):
        for changed in (self.a, self.b):
            job = Job()
            job.prepare(self.out, roots(self.a/'item.txt'), 'replace')
            (changed/'item.txt').write_text('changed')
            with self.assertRaisesRegex(CopyStop, 'changed'):
                job.execute()
            self.assertEqual((changed/'item.txt').read_text(), 'changed')
            self.assertEqual(list(self.b.glob('*.part')), [])

    def test_target_replaced(self):
        job = Job()
        job.prepare(self.out, roots(self.a/'item.txt'), 'rename')
        self.b.rename(self.b.with_name('old'))
        self.b.mkdir()
        with self.assertRaisesRegex(CopyStop, 'changed'):
            job.execute()
        self.assertEqual(list(self.b.iterdir()), [])

    def test_new_conflict_after_scan(self):
        job = Job()
        job.prepare(self.out, roots(self.a/'item.txt'), 'rename')
        (self.b/'item (2).txt').write_text('race')
        with self.assertRaises(FileExistsError):
            job.execute()
        self.assertEqual((self.b/'item (2).txt').read_text(), 'race')
        self.assertEqual(list(self.b.glob('*.part')), [])

    def test_depth(self):
        deep = self.a
        for _ in range(51):
            deep = deep/'d'
            deep.mkdir()
        with self.assertRaisesRegex(CopyStop, 'limit'):
            Job().prepare(self.out, roots(self.a), 'rename')

    def test_transport(self):
        view = b'PW-MAP-1 11 22 @1 80 24\n%1 0 0 39 23 L2E=\n%2 40 0 40 23 '+base64.b64encode(self.out)+b'\n'
        digest = hashlib.sha256(view).hexdigest().encode()
        arg = base64.b64encode(path(self.a/'item.txt'))
        for changed, policy, result in [(True, b'+', 'pane'), (False, b'-', 'cancel'), (False, b'+', 'ok')]:
            lines = iter([view.decode(), 'different' if changed else view.decode()])
            stdin = io.TextIOWrapper(io.BytesIO(digest+b' %2 rename 1:'+arg+b'\n+\n'+policy+b'\n'))
            stdout = io.StringIO()
            with patch.dict(scope, pane_map=lambda: next(lines)), patch.object(sys, 'stdin', stdin), patch.object(sys, 'stdout', stdout):
                scope['copy_main']()
            self.assertIn('PW-MORE-1 scan', stdout.getvalue())
            self.assertIn('PW-COPY-1 '+result+' ', stdout.getvalue())
            self.assertEqual((self.b/'item (2).txt').exists(), result == 'ok')


if __name__ == '__main__':
    unittest.main()
