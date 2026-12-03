"""Bake tiling wet-grass and dry-dirt albedos for the Wetlands mod."""
import json
import os

import numpy as np
from PIL import Image

ROOT = os.path.normpath(os.path.join(os.path.dirname(__file__), ".."))
OUT = os.path.join(ROOT, "Wetlands", "Textures")
SIZE = 512


def tileable_noise(size, period, seed):
    rng = np.random.RandomState(seed)
    grid = rng.rand(period + 1, period + 1).astype(np.float32)
    grid[-1] = grid[0]
    grid[:, -1] = grid[:, 0]
    ys = np.linspace(0, period, size, endpoint=False)
    xs = np.linspace(0, period, size, endpoint=False)
    y0 = np.floor(ys).astype(np.int32)
    x0 = np.floor(xs).astype(np.int32)
    fy = (ys - y0)[:, None]
    fx = (xs - x0)[None, :]
    y1 = (y0 + 1) % period
    x1 = (x0 + 1) % period
    y0 %= period
    x0 %= period
    n00 = grid[y0[:, None], x0[None, :]]
    n10 = grid[y1[:, None], x0[None, :]]
    n01 = grid[y0[:, None], x1[None, :]]
    n11 = grid[y1[:, None], x1[None, :]]
    sy = fy * fy * (3 - 2 * fy)
    sx = fx * fx * (3 - 2 * fx)
    return n00 * (1 - sy) * (1 - sx) + n10 * sy * (1 - sx) + n01 * (1 - sy) * sx + n11 * sy * sx


def fbm(size, seed):
    total = np.zeros((size, size), dtype=np.float32)
    amplitude = 0.5
    period = 4
    for octave in range(5):
        total += tileable_noise(size, period, seed + octave * 17) * amplitude
        amplitude *= 0.5
        period *= 2
    total -= total.min()
    total /= max(total.max(), 1e-5)
    return total


def lerp(a, b, t):
    return a + (b - a) * t[:, :, None]


def save(name, rgb):
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, name + ".png")
    Image.fromarray(np.clip(rgb * 255, 0, 255).astype(np.uint8), "RGB").save(path)
    with open(path + ".meta.json", "w", encoding="utf-8") as handle:
        json.dump(
            {
                "isSprite": False,
                "isNormalMap": False,
                "linear": False,
                "generateMipmap": True,
                "width": SIZE,
                "height": SIZE,
            },
            handle,
        )
    print("wrote", path)


def wet_grass():
    dark = np.array([0.07, 0.20, 0.05], dtype=np.float32)
    light = np.array([0.28, 0.58, 0.14], dtype=np.float32)
    mud = np.array([0.16, 0.22, 0.08], dtype=np.float32)
    n = fbm(SIZE, 11)
    blades = fbm(SIZE, 29)
    ys = np.linspace(0, 32, SIZE, endpoint=False)[:, None]
    streak = (np.sin(ys * 6.3 + blades * 8) * 0.5 + 0.5) * blades
    grass = lerp(dark, light, np.clip(n * 0.55 + streak * 0.7, 0, 1))
    mix = np.clip(n * 0.35 + 0.2, 0, 1)[:, :, None]
    rgb = grass * (1 - mix * 0.35) + mud * (mix * 0.35)
    return np.clip(rgb, 0, 1)


def dry_dirt():
    dark = np.array([0.32, 0.20, 0.10], dtype=np.float32)
    light = np.array([0.52, 0.34, 0.18], dtype=np.float32)
    n = fbm(SIZE, 7)
    cracks = fbm(SIZE, 41)
    ys = np.arange(SIZE)[:, None]
    xs = np.arange(SIZE)[None, :]
    crack = np.minimum(
        np.abs(np.sin((xs / SIZE) * np.pi * 6 + n * 4)),
        np.abs(np.sin((ys / SIZE) * np.pi * 5 + cracks * 5)),
    )
    crack = np.clip(1.0 - crack * 8, 0, 1) * np.clip(cracks - 0.55, 0, 1) * 2
    rgb = lerp(dark, light, n)
    rgb *= (1 - np.clip(crack, 0, 0.55) * 0.55)[:, :, None]
    return np.clip(rgb, 0, 1)


def main():
    save("WetGrass", wet_grass())
    save("DryDirt", dry_dirt())


if __name__ == "__main__":
    main()
