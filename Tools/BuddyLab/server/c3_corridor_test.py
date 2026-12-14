"""A lateral alternative must preserve both endpoints and work on return."""
from unittest import TestCase
from unittest.mock import patch

from c3_corridor import refine


PATH = [(0,0,0),(2,0,0),(4,0,0)]


class Obstacle:
    def __init__(self,deny):
        self.deny=deny

    def check(self,requests):
        return [dict(ok=not self.deny(q['start'],q['end']),reason='edge') for q in requests]


class Corridors(TestCase):
    def test_straight(self):
        report=refine(Obstacle(lambda a,b:False),1,PATH)
        self.assertTrue(report['ok'])
        self.assertEqual(report['points'],PATH)
        self.assertFalse(report['changed'])

    def test_middle(self):
        def blocked(a,b):
            if a==PATH[1] or b==PATH[1]:
                return True
            return b[0]<a[0] and min(a[1],b[1])<0.
        with patch('c3_corridor._height',side_effect=lambda m,p:p[2]):
            result=refine(Obstacle(blocked),1,PATH)
        self.assertTrue(result['ok'])
        self.assertTrue(result['changed'])
        self.assertGreater(result['points'][1][1],0)
        self.assertEqual(result['points'][::2],PATH[::2])

    def test_failed_anchor(self):
        bad=Obstacle(lambda a,b:PATH[0] in (a,b))
        report=refine(bad,1,PATH)
        self.assertFalse(report['ok'])
        self.assertEqual(report['reason'],'unsafe_endpoint')
        self.assertFalse(report['points'])

    def test_partial_replies_and_reversals(self):
        class Missing:
            def check(self,requests):
                return []
        with self.assertRaises(ValueError):
            refine(Missing(),1,PATH)
        blocked=Obstacle(lambda a,b:a!=b)
        self.assertFalse(refine(blocked,1,[PATH[0],PATH[1],PATH[0]])['ok'])

    def test_no_height_or_drop(self):
        from c1_space import Fact
        surface=Fact('passage','test',1,0,0,3,'lab',0,1,value={'walkable':True})
        for entries in [[],[surface]]:
            with patch('c3_corridor.sample',return_value=entries):
                self.assertFalse(refine(Obstacle(lambda a,b:PATH[1] in (a,b)),1,PATH)['ok'])

    def test_no_shortcut_or_unknown_support(self):
        bad=Obstacle(lambda a,b:a!=b)
        with patch('c3_corridor._height',return_value=None):
            self.assertFalse(refine(bad,1,PATH)['ok'])
        self.assertFalse(refine(bad,1,PATH[:2])['ok'])
        with self.assertRaises(ValueError):
            refine(bad,1,PATH[:1])
