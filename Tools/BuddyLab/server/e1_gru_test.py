"""A tiny recurrent baseline, trained only on the supplied development fold."""
import hashlib
import importlib.util
import unittest
from types import SimpleNamespace
from unittest.mock import patch

if all(importlib.util.find_spec(name) for name in ('numpy', 'scipy', 'threadpoolctl')):
    import numpy as np
    from threadpoolctl import threadpool_info
    import e1_gru as gru
else:
    gru = None


@unittest.skipIf(gru is None, 'requires lab-risk Python')
class SequenceTests(unittest.TestCase):
    def test_gate_initialization(self):
        # The final row is the bias. Input variance scales as 1 / fan_in.
        gates, candidate, _, _ = gru._split(gru._initial(64))
        for kernel in (gates, candidate):
            self.assertTrue(np.all(kernel[-1] == 0))
            self.assertAlmostEqual(kernel[:-1].var() * 72, 1, delta=.2)

    def test_gradient(self):
        rng = np.random.default_rng(87)
        x = rng.normal(size=(6, 3, 4))
        y = np.arange(6) % 2
        w = gru._initial(x.shape[-1])
        _, grad = gru._loss(w, x, y)
        for i in range(len(w)):
            step = np.zeros_like(w)
            step[i] = 1e-5
            plus = gru._loss(w + step, x, y)[0]
            minus = gru._loss(w - step, x, y)[0]
            self.assertAlmostEqual(grad[i], (plus - minus) / 2e-5, places=7)

    def test_history_not_just_last_frame(self):
        # The final frame, mean and variance cannot distinguish these sequences.
        a = np.array([[1., -1., 0.], [-1., 1., 0.]])[:, :, None]
        train, y = np.tile(a, (12, 1, 1)), np.tile([0, 1], 12)
        model = gru.fit(train, y)
        p = model.predict(a)
        self.assertEqual(p.shape, (2,))
        self.assertLess(p[0], .1)
        self.assertGreater(p[1], .9)
        self.assertEqual(p[0], model.predict(a[:1])[0])
        again = gru.fit(train, y)
        np.testing.assert_array_equal(p, again.predict(a))
        self.assertEqual(model.digest(), again.digest())
        self.assertEqual(len(bytes.fromhex(model.digest())), hashlib.sha256().digest_size)
        self.assertNotEqual(model.digest(), gru.fit(train + 10, y).digest())
        self.assertNotEqual(model.digest(), gru.fit(train, 1 - y).digest())

    def test_invalid_fold_and_missing_history(self):
        x = np.ones((2, 3, 1))
        y = np.array([1, 0])
        for labels in ([0, 0], [1, 2], [1], [[1, 0]]):
            with self.assertRaises(ValueError):
                gru.fit(x, np.asarray(labels))
        model = gru.fit(x, y)
        for bad in (x[:, 1:], x[:, :, 0], x[:, :, :0], x * np.nan, x * np.inf):
            with self.assertRaises(ValueError):
                gru.fit(bad, y)
            with self.assertRaises(ValueError):
                model.predict(bad)
        with self.assertRaises(ValueError):
            model.predict(np.ones((2, 3, 2)))
        self.assertTrue(np.isfinite(model.predict(x)).all())

    def test_shift_and_scale_are_training_properties(self):
        x = np.array([[[-1.], [-2.], [0.]], [[1.], [2.], [0.]]])
        y = np.array([0, 1])
        a = gru.fit(x, y)
        shifted = 7 + x * 3
        b = gru.fit(shifted, y)
        np.testing.assert_allclose(a.predict(x), b.predict(shifted), atol=1e-7)
        edge = np.repeat(np.array([-1e-8, 1e-8])[:, None, None], 3, axis=1)
        np.testing.assert_array_equal(gru.fit(edge, y).scale, [1e-8])

    def test_failed_optimizer_has_no_model(self):
        for status, fun in ((2, .45), (0, np.nan)):
            with patch.object(gru, 'minimize', return_value=SimpleNamespace(status=status, fun=fun)):
                with self.assertRaises(ValueError):
                    gru.fit(np.ones((2, 3, 1)), [0, 1])

    def test_serial_blas_scope(self):
        # The outer evaluation runs many folds. Each fit and prediction gets
        # one BLAS thread, even if the caller has a larger pool.
        forward = gru._forward
        sizes = []

        def observe(*args):
            sizes.extend(lib['num_threads'] for lib in threadpool_info() if lib['user_api'] == 'blas')
            return forward(*args)

        x = np.ones((2, 3, 1))
        with gru.threadpool_limits(limits=2, user_api='blas'), patch.object(gru, '_forward', observe):
            gru.fit(x, [0, 1]).predict(x)
        self.assertTrue(all(n == 1 for n in sizes))
