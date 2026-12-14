"""Small three-step GRU for offline E1 comparisons. No model installation."""
from dataclasses import dataclass
from hashlib import sha256

import numpy as np
from scipy.optimize import minimize
from scipy.special import expit
from threadpoolctl import threadpool_limits

SEED = 73
HIDDEN = 8
L2 = .001
MAX_ITER = 24


def _initial(features):
    rng = np.random.default_rng(SEED)
    width = features + HIDDEN
    gates = rng.normal(0, width**-.5, (width + 1, 3 * HIDDEN))
    gates[-1] = 0
    return np.r_[gates.ravel(), rng.normal(0, HIDDEN**-.5, HIDDEN), 0.]


def _split(params):
    gates = params[:-HIDDEN - 1].reshape(-1, 3 * HIDDEN)
    return gates[:, :2 * HIDDEN], gates[:, 2 * HIDDEN:], params[-HIDDEN - 1:-1], params[-1]


def _forward(params, x):
    gates, candidate, out, bias = _split(params)
    history = []
    h = np.zeros((len(x), HIDDEN))
    for frame in x.transpose(1, 0, 2):
        inputs = np.column_stack((frame, h, np.ones(len(x))))
        update, reset = np.split(expit(inputs @ gates), 2, axis=1)
        reset_inputs = inputs.copy()
        reset_inputs[:, -HIDDEN - 1:-1] *= reset
        new = np.tanh(reset_inputs @ candidate)
        history.append((h, inputs, reset_inputs, update, reset, new))
        h = update * h + (1 - update) * new
    return h @ out + bias, h, history


def _loss(params, x, y):
    """Mean binary cross-entropy and its gradient through all three frames."""
    gates, candidate, out, _ = _split(params)
    logits, h, history = _forward(params, x)
    residual = (expit(logits) - y) / len(y)
    grad = np.zeros_like(params)
    dg, dc, dout, _ = _split(grad)
    dout[:] = h.T @ residual
    grad[-1] = residual.sum()
    dh = residual[:, None] * out
    recurrent = slice(-HIDDEN - 1, -1)
    for prev, inputs, reset_inputs, update, reset, new in reversed(history):
        dnew = dh * (1 - update) * (1 - new**2)
        dc += reset_inputs.T @ dnew
        drh = dnew @ candidate[recurrent].T
        dupdate = dh * (prev - new) * update * (1 - update)
        dreset = drh * prev * reset * (1 - reset)
        dgate = np.column_stack((dupdate, dreset))
        dg += inputs.T @ dgate
        dh = dh * update + drh * reset + dgate @ gates[recurrent].T
    loss = np.mean(np.logaddexp(0., logits) - y * logits)
    return loss + L2 * (params @ params) / 2, grad + L2 * params


def _sequence(x):
    x = np.asarray(x, dtype=float)
    if x.ndim != 3 or x.shape[1] != 3 or not x.shape[2] or not np.isfinite(x).all():
        raise ValueError('Expected finite [episode, 3, features] history')
    return x


@dataclass(frozen=True)
class Model:
    center: np.ndarray
    scale: np.ndarray
    weights: np.ndarray

    def predict(self, x):
        x = _sequence(x)
        if x.shape[2] != len(self.center):
            raise ValueError('Incompatible feature width')
        with threadpool_limits(limits=1, user_api='blas'):
            logits, _, _ = _forward(self.weights, (x - self.center) / self.scale)
        return expit(logits)

    def digest(self):
        digest = sha256()
        for array in (self.center, self.scale, self.weights):
            digest.update(np.asarray(array, dtype='<f8').tobytes())
        return digest.hexdigest()


def fit(train, labels):
    x = _sequence(train)
    y = np.asarray(labels, dtype=float)
    if y.shape != (len(x),) or not np.array_equal(np.unique(y), [0, 1]):
        raise ValueError('Expected one label per episode and both binary classes')
    center = x.mean(axis=(0, 1))
    scale = x.std(axis=(0, 1))
    scale[scale < 1e-8] = 1.
    with threadpool_limits(limits=1, user_api='blas'):
        result = minimize(_loss, _initial(x.shape[2]), args=((x - center) / scale, y),
                          method='L-BFGS-B', jac=True, options=dict(maxiter=MAX_ITER, maxfun=48))
    if result.status not in (0, 1) or not np.isfinite(result.fun):
        raise ValueError('Non-finite or failed offline GRU optimization')
    return Model(center, scale, result.x)
