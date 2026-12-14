"""C3 interface: directed support, no stale success or silent partial replies."""
from io import StringIO
from unittest import TestCase
from unittest.mock import MagicMock, patch

from c3_footing import check, Probe


EDGE = dict(map_id=1,start=(0,1,3),end=(1,1,3))


def worker(lines):
    process = MagicMock()
    process.stdout = StringIO(lines)
    process.wait.return_value = 0
    return process


class Footing(TestCase):
    @patch('c3_footing.subprocess.Popen')
    def test_repeat_and_reversal(self,popen):
        process = worker('supported 3 1.7\nside_gap 2 0.25\nsupported 3 3.5\n')
        popen.return_value = process
        with Probe() as probe:
            forward,reverse = probe.check([EDGE,dict(EDGE,start=EDGE['end'],end=EDGE['start'])])
            again, = probe.check([EDGE])
        self.assertTrue(forward['ok'])
        self.assertTrue(forward['narrow'])
        self.assertEqual(forward['samples'],3)
        self.assertFalse(reverse['ok'])
        self.assertEqual(reverse['reason'],'side_gap')
        self.assertTrue(again['ok'])
        self.assertFalse(again['narrow'])
        self.assertEqual(popen.call_count,1)
        self.assertEqual(process.stdin.write.call_count,2)
        self.assertTrue(process.stdin.close.called)
        self.assertTrue(process.stdout.closed)
        with self.assertRaises(RuntimeError):
            probe.check([EDGE])

    @patch('c3_footing.subprocess.Popen')
    def test_data(self,popen):
        self.assertEqual(check([]),[])
        self.assertFalse(popen.called)
        for fields in [dict(start=(4,5)),dict(end=(1,2,float('nan'))),dict(map_id=True),
                       dict(map_id=1000),dict(radius=.01),dict(radius=4)]:
            with self.assertRaises(ValueError):
                check([dict(EDGE,**fields)])

    @patch('c3_footing.subprocess.Popen')
    def test_invalid_replies(self,popen):
        for row in ['','ok 5 1.2\n','supported 0 3.5\n','supported 3 nan\n',
                    'supported 3 .2\n','supported 3 4\n','supported -2 1\n']:
            popen.return_value = worker(row)
            with self.assertRaises(ValueError):
                check([EDGE])

    @patch('c3_footing.subprocess.Popen')
    def test_malformed_reply_invalidates_batch(self,popen):
        popen.return_value = worker('bad 2 3.5\nsupported 2 3.5\n')
        with Probe() as p:
            with self.assertRaises(RuntimeError):
                p.__enter__()
            with self.assertRaises(ValueError):
                p.check([EDGE,EDGE])
            with self.assertRaises(RuntimeError):
                p.check([EDGE])

    @patch('c3_footing.subprocess.Popen')
    def test_safe_boundary(self,popen):
        popen.return_value = worker('supported 2 .4\n'*34)
        self.assertEqual(len(check([EDGE]*34)),34)
        self.assertEqual(popen.return_value.stdin.write.call_count,2)

    @patch('c3_footing.subprocess.Popen')
    def test_unknown_is_never_safe(self,popen):
        popen.return_value = worker('missing_tile 0 -1\n')
        item, = check([EDGE])
        self.assertFalse(item['ok'])
        self.assertIsNone(item['clearance'])
        popen.return_value = worker('supported 3 3.5\n')
        popen.return_value.wait.return_value=2
        with self.assertRaises(RuntimeError):
            check([EDGE])
