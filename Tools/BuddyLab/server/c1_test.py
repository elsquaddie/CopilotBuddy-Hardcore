"""Regression tests of C1 queries from the caller's side."""
import json
from math import pi
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import c1
from c1_space import Fact
from c1_world import Atlas


class Survey(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.atlas = Atlas(self.root,20,0,assets=self.root)
        self.line = dict(name='lane',map=0,points=[[0,0,0],[10,0,0]])

    def test_approach(self):
        patrol = Fact('patrol','1',0,0,0,0,'path',0,30,end=(10,0,0),value={'hostile':True})
        with patch('c1_world.catalog',return_value=[patrol]) as load:
            lane = c1.survey(self.atlas,[self.line],1,0)['lane']
            self.assertEqual({'aligned':2},lane['forward']['hostile_segments'])
            self.assertEqual({'opposed':2},lane['back']['hostile_segments'])
            self.assertEqual({'None':2},lane['back']['support'])
            self.assertEqual(load.call_count,1)
            with self.assertRaises(ValueError):
                c1.survey(self.atlas,[self.line,self.line],1,0)

    def test_partial_surface_result_and_missing_result(self):
        with patch('c1.subprocess.run') as command:
            command.return_value.stdout = 'wall\nmissing_tile\n'
            forward,back = list(c1.segments([self.line],5))
            self.assertFalse(forward[2]['walkable'])
            self.assertIsNone(back[2]['walkable'])
            self.assertAlmostEqual(back[2]['heading'],pi)
            command.return_value.stdout = 'connected\n'
            with self.assertRaises(ValueError):
                list(c1.segments([self.line],5))

    def test_one_closed_clock(self):
        with patch('c1_memory.facts',return_value=[]) as facts:
            self.assertEqual(self.atlas.replay('trial'),0)
            facts.assert_called_once_with(self.root,'trial',0)
            with self.assertRaises(ValueError):
                self.atlas.replay('other')

    def test_cli_frame(self):
        name = 'field-20260101-111111.jsonl'
        (self.root/'agent').mkdir()
        frame = dict(Level=3,Time=22,Map=1,Pos=dict(X=2,Y=4,Z=6),Units=[])
        data = json.dumps(dict(frame=frame,session='a'))
        (self.root/'agent'/name).write_text(data+'\n')
        with patch('c1_world.catalog',return_value=[]), patch('c1_world.sample',return_value=[]):
            result = c1.from_frame(self.root,name,1,0)
            self.assertEqual([row['time'] for row in result],[22,23])
            with self.assertRaises(ValueError):
                c1.from_frame(self.root,'../'+name,1,0)

    def test_point_and_survey(self):
        options = SimpleNamespace(frame=None,run=None,level=4,at=6,point=['0','0','0','0'],
                                  heading=None,reach=0,survey=None,segments=False,details=False)
        with patch('c1_world.catalog',return_value=[]), patch('c1_world.sample',return_value=[]):
            self.assertTrue(c1.query(options)['catalog'])
            options.survey = self.root/'survey.json'
            options.survey.write_text(json.dumps([self.line]))
            self.assertEqual(c1.query(options)['paths']['lane']['forward']['n'],2)

    def test_main(self):
        with patch('sys.argv',['c1','--point','0','1','2','3','--level','20']), \
                patch('c1_world.catalog',return_value=[]),patch('c1_world.sample',return_value=[]), \
                patch('builtins.print') as response:
            c1.main()
            self.assertEqual(json.loads(response.call_args.args[0])['xyz'],[1,2,3])

    def test_recording_cannot_mix_timeline(self):
        args = SimpleNamespace(frame='field-20260101-111111.jsonl',row=1,at=7,run=None,level=None,reach=0)
        with self.assertRaises(ValueError):
            c1.query(args)
        args.at = 0
        with patch('c1.from_frame',return_value=[]) as replay:
            self.assertEqual(c1.query(args),[])
            replay.assert_called_once_with(c1.ROOT,args.frame,1,0)

    def test_geometry_bounds(self):
        with self.assertRaises(ValueError):
            list(c1.route(0,[[0,1]]))
        p = next(c1.route(0,[[1,2,3]]))
        self.assertEqual(c1.relation(p,dict(end=None)),'unknown')
        edge = Fact('patrol','large',0,-1000,-1000,0,'test',0,1,end=(1000,1000,0))
        self.atlas.space.add(edge)
        self.assertEqual(self.atlas.space.near(c1.Point(0,500,500,0),0),[edge])
