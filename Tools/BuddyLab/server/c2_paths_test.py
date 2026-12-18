"""Pure C2 tests. Native Detour is checked by the separate local survey."""
from unittest import TestCase
from unittest.mock import patch

from c2_paths import routes


class Paths(TestCase):
    def setUp(self):
        self.req = dict(map_id=1,start=(0,0,1),end=(20,0,1),avoid=[])

    def test_nonfinite_and_negative(self):
        for updates in (dict(map_id=-1),dict(map_id=True),dict(end=[1,2]),
                        dict(start=(0,0,float('inf'))),dict(avoid=[(3,3,3,-1)])):
            with self.assertRaises(ValueError):
                routes([dict(self.req,**updates)])

    def test_empty(self):
        self.assertEqual(routes([]),[])

    @patch('c2_paths.subprocess.run')
    def test_batch(self, cmd):
        cmd.return_value.stdout = 'connected 2 0 0 1 20 0 1\nwall 3 0 0 1 10 2 1 20 0 1\n'
        direct,detour = routes([self.req,self.req])
        self.assertEqual(cmd.call_count,1)
        self.assertEqual(direct,dict(direct='connected',paths=[dict(kind='direct',
            points=[(0,0,1),(20,0,1)])]))
        self.assertEqual(detour['direct'],'wall')
        self.assertEqual(detour['paths'][0]['kind'],'detour')

    @patch('c2_paths.subprocess.run')
    def test_reject_partial(self, cmd):
        for output in ('connected 2 0 0 1 19 0 1\n','connected 2 0 0 1 nan 0 1\n',
                       'wall 0\nwall 0\n','connected 0\n','wall 3 0 0 1 110 0 1 20 0 1'):
            cmd.return_value.stdout = output
            with self.assertRaises(ValueError):
                routes([self.req])

    @patch('c2_paths.subprocess.run')
    def test_sides_and_height_isolation(self, cmd):
        cmd.return_value.stdout = ('connected 2 0 0 1 20 0 1\n'
                                   'connected 3 0 0 1 10 -5 1 20 0 1\n'
                                   'connected 3 0 0 1 10 5 1 20 0 1\n')
        result, = routes([dict(self.req,avoid=[(10,0,1,3),(10,0,21,3)])])
        self.assertEqual([p['kind'] for p in result['paths']],['direct','detour','detour'])
        self.assertEqual(len(cmd.call_args.kwargs['input'].splitlines()),3)

    @patch('c2_paths.subprocess.run')
    def test_zero_extent_and_missing_mesh(self,cmd):
        cmd.return_value.stdout = 'no_ground 0\nmissing_tile 0\n'
        result = routes([dict(self.req,avoid=[(10,0,1,0)]),
                         dict(self.req,end=(0,0,7),avoid=[(0,0,2,6)])])
        self.assertEqual(result,[dict(direct='no_ground',paths=[]),
                                 dict(direct='missing_tile',paths=[])])
        self.assertEqual(len(cmd.call_args.kwargs['input'].splitlines()),2)

    @patch('c2_paths.subprocess.run')
    def test_bad_native_status(self,cmd):
        for status in ('unknown','missing_tile','no_ground','out_of_range'):
            cmd.return_value.stdout = status+' 2 0 0 1 20 0 1\n'
            with self.assertRaises(ValueError):
                routes([self.req])

    @patch('c2_paths.subprocess.run')
    def test_respect_actual_endpoints_and_limit(self,cmd):
        cmd.return_value.stdout = 'connected 2 0 0 1 100 0 1\n'
        request = dict(self.req,end=(100.0,0,1))
        self.assertEqual(routes([request])[0]['paths'][0]['points'][-1],request['end'])
        for end in [(100.001,0,1),(100,0,2)]:
            with self.assertRaises(ValueError):
                routes([dict(request,end=end)])
        cmd.return_value.stdout = 'connected 2 0.02 0 1 20 0 1\n'
        with self.assertRaises(ValueError):
            routes([self.req])

    @patch('c2_paths.subprocess.run')
    def test_snap_tolerance(self,cmd):
        cmd.return_value.stdout = 'connected 2 0 0.01 1 20 0.01 1\n'
        route, = routes([self.req])
        self.assertEqual(route['paths'][0]['points'],[self.req['start'],self.req['end']])
