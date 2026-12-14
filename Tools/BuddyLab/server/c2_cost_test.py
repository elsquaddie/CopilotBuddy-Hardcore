"""Regression tests for a proposed walk on an already verified Detour path."""
from dataclasses import replace
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from c1_space import Fact
from c1_world import Atlas
from c2_cost import assess


class RouteCost(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        self.atlas = Atlas(root, 20, 0, assets=root)
        self.atlas.loaded.add(1)
        self.enemy = Fact('aggro','7',1,5,0,0,'test',0,86400,radius=2,
                          value=dict(spawn='7',high=20,entry=17,hostile=True))
        self.path = [(0,0,0),(10,0,0)]

    def cost(self, points=None, depart=1, **options):
        return assess(self.atlas, 1, self.path if points is None else points, depart, 5, **options)

    def add(self, **options):
        self.atlas.space.add(replace(self.enemy,**options))

    def test_exact_contact_and_floor(self):
        self.add(y=2,z=4)
        self.assertIn('new_aggro',self.cost()['blocks'])
        self.assertFalse(self.cost([(0,-.01,0),(10,-.01,0)])['blocks'])
        self.assertFalse(self.cost([(0,0,-.01),(10,0,-.01)])['hazards'])

    def test_pursuit_cannot_expand_group(self):
        self.add()
        self.assertFalse(self.cost(target='7',chasing=True)['blocks'])
        self.add(key='8',value=dict(self.enemy.value,spawn='8'))
        self.assertIn('pursuit_group',self.cost(target='7',chasing=True)['blocks'])
        self.assertFalse(self.cost(target='7',chasing=True,tracked={'8'})['blocks'])
        self.assertIn('pursuit_group',self.cost(target='7',chasing=True,tracked={'9'})['blocks'])

    def test_patrol_is_not_multiple_enemies(self):
        patrol = dict(layer='patrol',end=(5,6,0),y=-6,key='7:9:1',radius=.1)
        self.add(**patrol)
        one = self.cost()
        self.assertIn('patrol_unresolved',one['blocks'])
        self.add(**dict(patrol,key='7:9:2'))
        doubled = self.cost([(0,0,0),(2,0,0),(6,0,0),(10,0,0)])
        for key in ('risk','supplies','seconds','hazards'):
            self.assertEqual(one[key],doubled[key])
        self.assertFalse(self.cost(tracked={'7'})['blocks'])
        self.add(**dict(patrol,key='8:9:3',value={'hostile':False,'spawn':'8'}))
        self.assertFalse(self.cost(tracked={'7'})['hazards'])

    def test_archived_path_failures_do_not_leak_or_multiply(self):
        incident = dict(layer='incident',seen=2,ttl=2,value=dict(kind='no_escape_path',serial=33))
        self.add(**incident)
        self.assertFalse(self.cost(depart=2,now=1)['hazards'])
        one = self.cost(depart=2)
        self.assertFalse(one['blocks'])
        self.assertTrue(one['hazards'])
        self.add(key='8',**incident)
        self.assertEqual(one['risk'],self.cost(depart=2)['risk'])
        self.add(key='9',**dict(incident,value=dict(kind='death',serial=33)))
        self.assertGreater(self.cost(depart=2)['risk'],one['risk'])
        self.assertFalse(self.cost(depart=4,now=2)['hazards'])

    def test_respawn_is_a_forecast_not_safe_passage(self):
        self.add()
        self.add(layer='respawn',radius=0,value=dict(self.enemy.value,delay=6))
        self.atlas.death(1,'7',17,1)
        short = self.cost([(5,0,0),(6,0,0)],now=1)
        self.assertFalse(short['blocks'])
        early = self.cost(depart=3,now=1)
        due = self.cost(depart=6,now=1)
        self.assertIn('new_aggro',early['blocks'])
        self.assertGreater(due['risk'],early['risk'])
        self.assertIn('new_aggro',self.cost(depart=8)['blocks'])

    def test_road_and_time(self):
        path = self.cost()
        self.assertEqual(path['seconds'],2)
        self.assertGreater(self.cost([(0,0,0),(10,0,4)])['supplies'],path['supplies'])
        self.assertIn('catalog_expired',self.cost(depart=86399)['blocks'])
        with patch('c2_cost.sample', return_value=[replace(self.enemy,layer='road')]):
            self.assertLess(self.cost()['supplies'],path['supplies'])

    def test_validation_and_blockage(self):
        self.add(layer='passage',value=dict(walkable=False),heading=0,rank=2)
        self.assertIn('blocked_observation',self.cost()['blocks'])
        self.assertFalse(self.cost(self.path[::-1])['blocks'])
        for path in ([],[(0,0,0),(1,float('nan'),3)]):
            with self.assertRaises(ValueError):
                self.cost(path)
        with self.assertRaises(ValueError):
            self.cost(now=2)

    def test_stale_positive_frame_is_not_a_safe_gap(self):
        self.add(rank=2,source='frame',ttl=.2,seen=1)
        self.assertIn('stale_aggro',self.cost(now=1)['blocks'])
        self.assertFalse(self.cost(now=1,tracked={'7'})['blocks'])

    def test_forecast_only_when_on_site(self):
        self.add()
        self.add(layer='respawn',radius=0,value=dict(self.enemy.value,delay=6))
        self.atlas.death(1,'7',17,1)
        # At t=7 the hero is at X=20, already beyond aggro.
        path = [(0,0,0),(50,0,0)]
        self.assertNotIn('respawn:7',self.cost(path,depart=3,now=1)['hazards'])
        self.assertIn('respawn:7',self.cost(path,depart=6,now=1)['hazards'])
        # Aggro returns exactly at the one-second boundary, even if it is the endpoint.
        self.assertIn('new_aggro',self.cost(now=1,points=[(0,0,0),(5,0,0)])['blocks'])

    def test_slope_crosses_only_on_matching_floor(self):
        patrol = dict(layer='patrol',x=2,y=-3,z=6,end=(8,3,8),radius=.1,
                      value=dict(self.enemy.value,elite=True))
        self.add(**patrol)
        self.assertFalse(self.cost()['hazards'])
        crossing = self.cost([(0,0,4),(10,0,10)])
        self.assertIn('patrol_unresolved',crossing['blocks'])
        self.assertEqual(crossing['risk'],16)
        self.assertFalse(self.cost([(0,0,25),(10,0,20)])['hazards'])
        with self.assertRaises(ValueError):
            self.cost([(0,0)])

    def test_observed_positions(self):
        enemy = replace(self.enemy,source='frame',rank=2)
        self.atlas.recent[enemy.identity] = enemy
        self.assertIn('new_aggro',self.cost()['blocks'])
        self.assertFalse(self.cost(tracked={'7'})['blocks'])

    def test_exact_review_for_catalog_and_wall(self):
        self.assertIn('catalog_expired',self.cost(depart=86398)['blocks'])
        self.assertFalse(self.cost(depart=86397.99)['blocks'])
        self.add(layer='passage',value=dict(walkable=False),y=2)
        self.assertIn('blocked_observation',self.cost()['blocks'])
        self.assertFalse(self.cost([(0,-.25,0),(10,-.25,0)])['blocks'])

    def test_respawn_at_exact_detection_radius(self):
        self.add()
        self.add(layer='respawn',radius=0,value=dict(self.enemy.value,delay=6))
        self.atlas.death(1,'7',17,1)
        at = self.cost([(0,2,0),(10,2,0)],depart=6,now=1)
        beyond = self.cost([(0,2.25,0),(10,2.25,0)],depart=6,now=1)
        self.assertIn('respawn:7',at['hazards'])
        self.assertNotIn('respawn:7',beyond['hazards'])
