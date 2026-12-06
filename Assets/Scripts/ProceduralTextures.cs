using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Surface textures generated in code (no image files): wood planks, wallpaper, ceramic tiles, concrete, fabric,
/// brushed metal, rust, crate wood and a patterned rug. Each one has a light albedo (multiplied by the material
/// color) and a normal map made from its height. Generated once and kept for the whole session.
/// </summary>
public static class ProceduralTextures
{
    public enum Kind { Planks, Wallpaper, Tiles, Concrete, Fabric, Metal, Rust, CrateWood, Rug, Grass }

    public struct Set
    {
        public Texture2D albedo, normal;
        /// <summary>World units covered by one repeat of the texture.</summary>
        public float worldSize;
    }

    static readonly Dictionary<Kind, Set> cache = new Dictionary<Kind, Set>();
    const int N = 512;

    public static Set Get(Kind k)
    {
        if (cache.TryGetValue(k, out Set s) && s.albedo != null) return s;
        var alb = new Color[N * N];
        var height = new float[N * N];
        float world = 4f;
        switch (k)
        {
            case Kind.Planks: Planks(alb, height, 6, 0.22f); world = 4f; break;
            case Kind.CrateWood: Planks(alb, height, 4, 0.35f); world = 1.6f; break;
            case Kind.Wallpaper: Wallpaper(alb, height); world = 2.6f; break;
            case Kind.Tiles: Tiles(alb, height, 4); world = 2f; break;
            case Kind.Concrete: Concrete(alb, height, false); world = 6f; break;
            case Kind.Grass: Concrete(alb, height, true); world = 8f; break;
            case Kind.Fabric: Fabric(alb, height); world = 0.8f; break;
            case Kind.Metal: Metal(alb, height); world = 2f; break;
            case Kind.Rust: Rust(alb, height); world = 2f; break;
            case Kind.Rug: Rug(alb, height); world = 3f; break;
        }
        s = new Set
        {
            albedo = MakeTex(alb, false, k + "_Albedo"),
            normal = MakeTex(NormalFromHeight(height, k == Kind.Fabric ? 2f : 4f), true, k + "_Normal"),
            worldSize = world
        };
        cache[k] = s;
        return s;
    }

    static Texture2D MakeTex(Color[] px, bool linear, string name)
    {
        var t = new Texture2D(N, N, TextureFormat.RGBA32, true, linear)
        {
            name = name,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 8
        };
        t.SetPixels(px);
        t.Apply(true, true);
        return t;
    }

    // ------------------------------------------------------------------ noise helpers

    static float Fbm(float x, float y, int oct = 4)
    {
        float v = 0f, a = 0.5f, f = 1f;
        for (int i = 0; i < oct; i++)
        {
            v += a * Mathf.PerlinNoise(x * f + 17.3f * i, y * f + 9.1f * i);
            f *= 2f;
            a *= 0.5f;
        }
        return v;
    }

    /// <summary>Tileable fbm: blends four shifted copies so the texture repeats without seams.</summary>
    static float TFbm(int x, int y, float scale, int oct = 4)
    {
        float u = x / (float)N, v = y / (float)N;
        float a = Fbm(u * scale, v * scale, oct);
        float b = Fbm((u - 1f) * scale, v * scale, oct);
        float c = Fbm(u * scale, (v - 1f) * scale, oct);
        float d = Fbm((u - 1f) * scale, (v - 1f) * scale, oct);
        return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
    }

    static float Hash(int a, int b)
    {
        unchecked
        {
            int h = a * 374761393 + b * 668265263;
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
        }
    }

    static Color Gray(float v) => new Color(v, v, v, 1f);

    // ------------------------------------------------------------------ patterns

    static void Planks(Color[] alb, float[] h, int rows, float tint)
    {
        int rowH = N / rows;
        for (int y = 0; y < N; y++)
        {
            int row = y / rowH;
            float inRow = (y % rowH) / (float)rowH;
            int boards = 2;
            float offset = Hash(row, 3) * N;
            for (int x = 0; x < N; x++)
            {
                float xs = (x + offset) % N;
                int board = (int)(xs / (N / boards));
                float inBoard = (xs % (N / boards)) / (N / boards);
                float id = Hash(row * 7 + board, 11);
                // Grain: long streaks along the board, with knots.
                float grain = Mathf.PerlinNoise(xs * 0.012f + id * 40f, y * 0.25f + id * 13f);
                float rings = Mathf.Sin((y * 0.9f + grain * 18f + id * 30f)) * 0.5f + 0.5f;
                float knotD = Vector2.Distance(new Vector2(inBoard, inRow), new Vector2(0.3f + id * 0.4f, 0.5f));
                float knot = Mathf.Clamp01(1f - knotD * 9f) * (id > 0.6f ? 1f : 0f);
                float v = 0.72f + 0.16f * grain + 0.07f * rings - 0.25f * knot + (id - 0.5f) * tint;
                // Seams between boards / rows.
                float seamY = Mathf.Min(inRow, 1f - inRow) * rowH;
                float seamX = Mathf.Min(inBoard, 1f - inBoard) * (N / boards);
                float seam = Mathf.Clamp01(Mathf.Min(seamY, seamX) / 2.2f);
                v *= Mathf.Lerp(0.35f, 1f, seam);
                float wear = TFbm(x, y, 6f, 3);
                v *= 0.88f + 0.2f * wear;
                alb[y * N + x] = new Color(v * 1.03f, v, v * 0.95f, 1f);
                h[y * N + x] = seam * 0.8f + grain * 0.15f + rings * 0.05f;
            }
        }
    }

    static void Wallpaper(Color[] alb, float[] h)
    {
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                // Vertical stripes with a small diamond motif, aged with stains and a darker band at the bottom.
                float u = x / (float)N * 8f;
                float stripe = Mathf.Abs(Mathf.Sin(u * Mathf.PI));
                float band = stripe > 0.92f ? 0.85f : 1f;
                float cx = (x % 64) - 32f, cy = (y % 64) - 32f;
                float diamond = Mathf.Abs(cx) + Mathf.Abs(cy) < 9f ? 0.9f : 1f;
                float stain = TFbm(x, y, 3f, 4);
                float v = 0.82f * band * diamond * (0.82f + 0.25f * stain);
                float bottom = Mathf.Clamp01(1f - y / (N * 0.35f));
                v *= 1f - 0.2f * bottom * stain;
                alb[y * N + x] = new Color(v, v * 0.97f, v * 0.9f, 1f);
                h[y * N + x] = (band < 1f ? 0.4f : 0.5f) + (diamond < 1f ? 0.05f : 0f) + stain * 0.05f;
            }
    }

    static void Tiles(Color[] alb, float[] h, int count)
    {
        int size = N / count;
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int tx = x / size, ty = y / size;
                float fx = (x % size) / (float)size, fy = (y % size) / (float)size;
                float edge = Mathf.Min(Mathf.Min(fx, 1f - fx), Mathf.Min(fy, 1f - fy)) * size;
                float grout = Mathf.Clamp01((edge - 2f) / 3f);
                float id = Hash(tx, ty);
                float dirt = TFbm(x, y, 5f, 4);
                float v = Mathf.Lerp(0.42f, 0.92f + (id - 0.5f) * 0.08f, grout) * (0.9f + 0.12f * dirt);
                alb[y * N + x] = Gray(v);
                // Bevelled tile edges.
                h[y * N + x] = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((edge - 1f) / 8f));
            }
    }

    static void Concrete(Color[] alb, float[] h, bool grass)
    {
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float big = TFbm(x, y, 4f, 5);
                float fine = Hash(x, y);
                float v = 0.62f + 0.32f * big + 0.08f * (fine - 0.5f);
                if (grass)
                {
                    float blade = TFbm(x, y, 40f, 2);
                    alb[y * N + x] = new Color(v * 0.85f, v * (0.95f + 0.2f * blade), v * 0.7f, 1f);
                    h[y * N + x] = big * 0.4f + blade * 0.6f;
                }
                else
                {
                    float pits = fine > 0.985f ? 0.6f : 1f;
                    alb[y * N + x] = Gray(v * pits);
                    h[y * N + x] = big * 0.6f + (pits < 1f ? -0.3f : 0f) + fine * 0.05f;
                }
            }
    }

    static void Fabric(Color[] alb, float[] h)
    {
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float wx = Mathf.Sin(x * Mathf.PI / 4f), wy = Mathf.Sin(y * Mathf.PI / 4f);
                bool over = ((x / 4) + (y / 4)) % 2 == 0;
                float weave = over ? Mathf.Abs(wx) : Mathf.Abs(wy);
                float fuzz = TFbm(x, y, 12f, 3);
                float v = 0.78f + 0.14f * weave + 0.12f * (fuzz - 0.5f);
                alb[y * N + x] = Gray(v);
                h[y * N + x] = weave * 0.6f + fuzz * 0.2f;
            }
    }

    static void Metal(Color[] alb, float[] h)
    {
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float brush = Mathf.PerlinNoise(x * 0.004f, y * 0.6f) * 0.6f + Hash(0, y) * 0.4f;
                float smudge = TFbm(x, y, 3f, 4);
                float scratch = Hash(x / 3, y) > 0.997f ? 1f : 0f;
                float v = 0.7f + 0.12f * brush + 0.15f * (smudge - 0.5f) + 0.15f * scratch;
                alb[y * N + x] = Gray(v);
                h[y * N + x] = brush * 0.2f - scratch * 0.3f;
            }
    }

    static void Rust(Color[] alb, float[] h)
    {
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float blot = TFbm(x, y, 5f, 5);
                float flake = TFbm(x, y, 22f, 3);
                float rust = Mathf.SmoothStep(0.35f, 0.65f, blot);
                Color metal = new Color(0.62f, 0.6f, 0.58f);
                Color orange = new Color(1f, 0.62f, 0.4f) * (0.75f + 0.35f * flake);
                Color c = Color.Lerp(metal, orange, rust);
                c.a = 1f;
                alb[y * N + x] = c;
                h[y * N + x] = rust * 0.5f + flake * 0.4f * rust;
            }
    }

    static void Rug(Color[] alb, float[] h)
    {
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float u = x / (float)N - 0.5f, v = y / (float)N - 0.5f;
                float border = Mathf.Max(Mathf.Abs(u), Mathf.Abs(v));
                float ring = border > 0.42f ? 0.6f : (border > 0.38f ? 1.05f : 1f);
                float diamond = Mathf.Abs(u) + Mathf.Abs(v);
                float motif = Mathf.Sin(diamond * 40f) > 0.6f ? 1.12f : 1f;
                float medallion = diamond < 0.18f ? 1.18f : 1f;
                float fuzz = TFbm(x, y, 20f, 2);
                float worn = TFbm(x, y, 3f, 4);
                float val = 0.7f * ring * motif * medallion * (0.85f + 0.2f * fuzz) * (0.8f + 0.3f * worn);
                alb[y * N + x] = new Color(val, val * 0.92f, val * 0.85f, 1f);
                h[y * N + x] = fuzz * 0.5f + (ring < 1f ? 0.2f : 0f);
            }
    }

    // ------------------------------------------------------------------ normal map

    /// <summary>Tangent-space normal map from a height field (RGB normal, alpha 1: URP unpacks it correctly).</summary>
    static Color[] NormalFromHeight(float[] h, float strength)
    {
        var n = new Color[N * N];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float l = h[y * N + (x + N - 1) % N], r = h[y * N + (x + 1) % N];
                float d = h[((y + N - 1) % N) * N + x], u = h[((y + 1) % N) * N + x];
                Vector3 nn = new Vector3((l - r) * strength, (d - u) * strength, 1f).normalized;
                n[y * N + x] = new Color(nn.x * 0.5f + 0.5f, nn.y * 0.5f + 0.5f, nn.z * 0.5f + 0.5f, 1f);
            }
        return n;
    }
}
