import unittest
from b5_search import assign, choose, verify_schedule, plan_for


def trial(key, level, won=True):
    return dict(key=key, level=level, variant=2, group='a', status='won' if won else 'escaped',
                quality=True, extra=False, reaggro=False, broken=False, min_hp=.90, potions=0,
                game_ms=10000, kills=int(won), enemies=[1000+level], kind='solo', applied=True,
                exposure=0, hero=level, cohort=0)


class Search(unittest.TestCase):
    def test_schedule(self):
        for index in range(25):
            seen = set()
            for c in range(0,8,2):
                ids = [assign(index, c*3+1+j, 0) for j in range(3)]
                self.assertEqual(len(set(ids)), 3)
                self.assertIn(0, ids)
                seen.update(ids)
            self.assertEqual(seen, set(range(9)))
            for n in range(1, 9):
                ids = [assign(index, 1+j, n) for j in range(3)]
                self.assertEqual(len(set(ids)), 3)
                self.assertIn(n, ids)
        self.assertEqual(assign(15,6,0,1),7)
        with self.assertRaises(ValueError):
            verify_schedule(1, 1, 0, 6, 0)

    def test_lineage(self):
        plan = {6:[dict(source=99, layout=1, opponents=[[1,6]])]}
        start = dict(level=6, cohort=4, layout=1, opponents=[dict(entry=1,level=6)])
        self.assertEqual(plan_for(plan,start,99)['source'], 99)
        with self.assertRaises(ValueError):
            plan_for(plan,start,98)
        with self.assertRaises(ValueError):
            plan_for(plan,dict(start,layout=2),99)

    def test_replication_only(self):
        pairs = [(dict(trial(str(i),i,False), variant=0),trial(str(100+i),i)) for i in [6,7]]
        rows = [b for _,b in pairs]
        self.assertEqual(choose(pairs,rows)['nominee'],2)
        self.assertFalse(choose(pairs,rows)['install'])
        self.assertEqual(choose(pairs[:1]*4,rows)['nominee'],0)
        for patch in [dict(status='died'), dict(min_hp=.11), dict(quality=False), dict(extra=True)]:
            self.assertEqual(choose(pairs,rows+[dict(rows[0],**patch)])['nominee'],0)
        self.assertEqual(choose([],rows)['nominee'],0)
