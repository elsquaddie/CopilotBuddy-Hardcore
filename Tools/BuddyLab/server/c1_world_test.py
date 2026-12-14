"""C1 queries use one verified input snapshot and one simulation clock."""
from dataclasses import replace
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from c1_space import Fact, Point
from c1_world import Atlas, catalog


class WorldTests(unittest.TestCase):
    def setUp(self):
        self.temp = TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.spot = Point(1,1,2,3,0)
        self.record = Fact('passage','a',1,1,2,3,'nav',0,15,value={'walkable':True})
        self.atlas = Atlas(self.root,20,0,assets=self.root)
        self.atlas.space.add(self.record)

    def test_blockage_overrides_mesh_and_expires(self):
        self.atlas.space.add(replace(self.record,key='other',rank=2,source='observed',seen=1,
                                    ttl=2,heading=0,value={'walkable':False}))
        with patch('c1_world.sample', return_value=[self.record]):
            self.assertFalse(self.atlas.at(self.spot,2)['walkable'])
            self.assertTrue(self.atlas.at(replace(self.spot,heading=3),2)['walkable'])
            self.assertTrue(self.atlas.at(self.spot,3)['walkable'])

    def test_nearby_ground_and_guard_never_prove_current_support(self):
        self.atlas.space.add(replace(self.record,layer='guard',x=31))
        with patch('c1_world.sample',return_value=[]):
            result = self.atlas.at(replace(self.spot,x=3),6,32)
            self.assertIsNone(result['walkable'])
            self.assertIn('guard',result['layers'])
            self.assertNotIn('passage',result['layers'])
            self.assertIsNone(self.atlas.at(self.spot,15)['walkable'])

    def test_explicit_death_does_not_predict_an_actual_respawn(self):
        timer = replace(self.record,layer='respawn', key='42', ttl=300,
                        value={'spawn':'42','delay':10,'entry':55})
        self.atlas.space.add(timer)
        self.atlas.space.add(replace(timer,layer='aggro',radius=20))
        self.atlas.death(1,'42',55,2)
        with self.assertRaises(ValueError):
            self.atlas.death(1,'42',65,4)
        post = self.atlas.at(self.spot,2)
        self.assertNotIn('aggro', post['layers'])
        self.assertEqual(post['layers']['respawn'][0]['value']['likely_at'],12)
        later = self.atlas.at(self.spot,12)
        self.assertNotIn('likely_at',later['layers']['respawn'][0]['value'])
        self.assertFalse(later['layers']['aggro'][0]['value'].get('confirmed',False))


    def test_observations_are_bounded_and_clock_scoped(self):
        actor = dict(Id=11, Hostile=True, Dead=False, Health=1, Aggro=2, Level=20,
                     Pos=dict(X=1,Y=2,Z=3))
        frame = dict(Level=20, Map=1, Time=1, Units=[actor])
        self.atlas.observe(frame,'a')
        self.assertIn('aggro',self.atlas.at(self.spot,1)['layers'])
        frame.update(Time=1.4)
        actor['Pos']['X'] = 200
        self.atlas.observe(frame,'a')
        self.assertNotIn('aggro',self.atlas.at(self.spot,1.4)['layers'])
        self.assertEqual(len(self.atlas.recent),1)
        for changed in [dict(Time=1),dict(Level=21)]:
            with self.assertRaises(ValueError):
                self.atlas.observe(dict(frame,**changed),'a')
        with self.assertRaises(ValueError):
            self.atlas.observe(frame,'b')
        with self.assertRaises(ValueError):
            self.atlas.at(self.spot,1)
        self.atlas.observe(dict(frame,Time=2.5,Units=[]),'a')
        self.assertFalse(self.atlas.recent)

    def test_catalog_integrity(self):
        (self.root/'c1').mkdir()
        (self.root/'world-index').mkdir()
        (self.root/'world-index/map-1.json').write_bytes(b'[]')
        manifest = []
        for name in ['actors','paths','transports']:
            path = self.root/f'c1/{name}-1.tsv'
            path.write_bytes(b'1\t2\t3\t4\t5\n' if name=='transports' else b'')
            manifest.append(sha256(path.read_bytes()).hexdigest()+'  '+path.name)
        (self.root/'c1/catalog.sha256').write_text('\n'.join(manifest))
        data = catalog(self.root,1,0,20)
        self.assertEqual([f.layer for f in data],['transport'])
        (self.root/'c1/paths-1.tsv').write_bytes(b'bad')
        with self.assertRaises(ValueError):
            catalog(self.root,1,0,20)
