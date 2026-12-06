using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Gives the level real surfaces at runtime: every level material (HS_Floor, HS_Wall, HS_Wood...) is swapped for a
/// copy with a procedural texture + normal map and a lighter, warmer color; primitive meshes get world-sized UVs so
/// textures never stretch. Also adds floating dust in the air and a dust puff under the player when running.
/// The .mat files on disk are not changed. Called from GridManager.Awake.
/// </summary>
public class VisualUpgrade : MonoBehaviour
{
    struct Look
    {
        public ProceduralTextures.Kind? kind;
        public Color color;
        public float smooth, metal, bump;
        public Look(ProceduralTextures.Kind? k, Color c, float s, float m = 0f, float b = 1f)
        { kind = k; color = c; smooth = s; metal = m; bump = b; }
    }

    static readonly Dictionary<string, Look> looks = new Dictionary<string, Look>
    {
        { "HS_Floor",             new Look(ProceduralTextures.Kind.Planks,    new Color(0.55f, 0.40f, 0.28f), 0.3f) },
        { "HS_FloorWood",         new Look(ProceduralTextures.Kind.Planks,    new Color(0.5f, 0.33f, 0.2f), 0.4f) },
        { "HS_FloorTile",         new Look(ProceduralTextures.Kind.Tiles,     new Color(0.8f, 0.82f, 0.8f), 0.65f) },
        { "HS_FloorConcrete",     new Look(ProceduralTextures.Kind.Concrete,  new Color(0.48f, 0.47f, 0.44f), 0.15f) },
        { "HS_FloorConcreteDark", new Look(ProceduralTextures.Kind.Concrete,  new Color(0.3f, 0.3f, 0.3f), 0.15f) },
        { "HS_FloorGarage",       new Look(ProceduralTextures.Kind.Concrete,  new Color(0.36f, 0.36f, 0.38f), 0.25f) },
        { "HS_Outside",           new Look(ProceduralTextures.Kind.Grass,     new Color(0.2f, 0.26f, 0.14f), 0.05f) },
        { "HS_Wall",              new Look(ProceduralTextures.Kind.Wallpaper, new Color(0.72f, 0.62f, 0.52f), 0.12f, 0f, 0.6f) },
        { "HS_Wood",              new Look(ProceduralTextures.Kind.CrateWood, new Color(0.55f, 0.38f, 0.22f), 0.3f) },
        { "HS_DarkWood",          new Look(ProceduralTextures.Kind.CrateWood, new Color(0.32f, 0.2f, 0.12f), 0.35f) },
        { "HS_Metal",             new Look(ProceduralTextures.Kind.Metal,     new Color(0.5f, 0.52f, 0.55f), 0.55f, 0.6f, 0.5f) },
        { "HS_Rust",              new Look(ProceduralTextures.Kind.Rust,      new Color(0.5f, 0.25f, 0.12f), 0.2f, 0.3f) },
        { "HS_Fabric",            new Look(ProceduralTextures.Kind.Fabric,    new Color(0.5f, 0.1f, 0.1f), 0.1f) },
        { "HS_Cloth",             new Look(ProceduralTextures.Kind.Fabric,    new Color(0.32f, 0.28f, 0.36f), 0.1f) },
        { "HS_Tile",              new Look(ProceduralTextures.Kind.Tiles,     new Color(0.85f, 0.87f, 0.85f), 0.7f) },
        { "HS_Rug",               new Look(ProceduralTextures.Kind.Rug,       new Color(0.55f, 0.12f, 0.12f), 0.05f) },
        { "HS_Cardboard",         new Look(ProceduralTextures.Kind.CrateWood, new Color(0.6f, 0.45f, 0.28f), 0.1f, 0f, 0.5f) },
        { "HS_Baseboard",         new Look(null,                              new Color(0.24f, 0.17f, 0.12f), 0.35f) },
    };

    static readonly Dictionary<Material, Material> upgraded = new Dictionary<Material, Material>();
    static readonly Dictionary<(Mesh, Vector3Int), Mesh> uvMeshes = new Dictionary<(Mesh, Vector3Int), Mesh>();
    static Material particleMat;

    ParticleSystem puff;
    Vector3 lastPlayerPos;
    float puffTimer;

    public static void Apply(GameObject host)
    {
        upgraded.Clear();
        uvMeshes.Clear();
        int n = 0;
        foreach (MeshRenderer r in FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (Upgrade(r)) n++;
        var v = host.GetComponent<VisualUpgrade>();
        if (v == null) v = host.AddComponent<VisualUpgrade>();
        v.BuildDust();
        Debug.Log("[VisualUpgrade] Textured " + n + " renderers.");
    }

    /// <summary>Upgrades every renderer under a root (used for objects spawned after load).</summary>
    public static void UpgradeAll(GameObject root)
    {
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true)) Upgrade(r);
    }

    static bool Upgrade(MeshRenderer r)
    {
        Material[] mats = r.sharedMaterials;
        bool changed = false, textured = false;
        for (int i = 0; i < mats.Length; i++)
        {
            Material m = mats[i];
            if (m == null) continue;
            Material up = GetUpgraded(m);
            if (up == null) continue;
            mats[i] = up;
            changed = true;
            if (up.GetTexture("_BaseMap") != null) textured = true;
        }
        if (!changed) return false;
        r.sharedMaterials = mats;
        if (textured) WorldUVs(r);
        return true;
    }

    static Material GetUpgraded(Material src)
    {
        if (upgraded.TryGetValue(src, out Material m)) return m;
        string key = src.name.Replace(" (Instance)", "");
        if (!looks.TryGetValue(key, out Look look)) return null;
        m = new Material(src) { name = key + "_Upgraded" };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", look.color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", look.smooth);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", look.metal);
        if (look.kind.HasValue && m.HasProperty("_BaseMap"))
        {
            ProceduralTextures.Set set = ProceduralTextures.Get(look.kind.Value);
            Vector2 tiling = Vector2.one / set.worldSize;
            m.SetTexture("_BaseMap", set.albedo);
            m.SetTextureScale("_BaseMap", tiling);
            if (m.HasProperty("_BumpMap"))
            {
                m.SetTexture("_BumpMap", set.normal);
                m.SetTextureScale("_BumpMap", tiling);
                m.SetFloat("_BumpScale", look.bump);
                m.EnableKeyword("_NORMALMAP");
            }
        }
        upgraded[src] = m;
        upgraded[m] = m;
        return m;
    }

    /// <summary>
    /// Replaces a primitive's mesh with a copy whose UVs are in world units (taken from the axis the face points along),
    /// so a 10 m wall shows ten times the texture of a 1 m box. Cached per mesh + scale.
    /// </summary>
    static void WorldUVs(MeshRenderer r)
    {
        var mf = r.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return;
        Mesh src = mf.sharedMesh;
        string n = src.name;
        if (n != "Cube" && n != "Quad" && n != "Plane") return;
        if (!src.isReadable) return;
        Vector3 s = r.transform.lossyScale;
        var key = (src, new Vector3Int(Mathf.RoundToInt(s.x * 100f), Mathf.RoundToInt(s.y * 100f), Mathf.RoundToInt(s.z * 100f)));
        if (!uvMeshes.TryGetValue(key, out Mesh mesh))
        {
            mesh = Instantiate(src);
            mesh.name = n + "_WorldUV";
            Vector3[] v = mesh.vertices;
            Vector3[] nr = mesh.normals;
            var uv = new Vector2[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                Vector3 p = Vector3.Scale(v[i], s);
                Vector3 a = new Vector3(Mathf.Abs(nr[i].x), Mathf.Abs(nr[i].y), Mathf.Abs(nr[i].z));
                if (a.y >= a.x && a.y >= a.z) uv[i] = new Vector2(p.x, p.z);
                else if (a.x >= a.z) uv[i] = new Vector2(p.z * Mathf.Sign(nr[i].x), p.y);
                else uv[i] = new Vector2(-p.x * Mathf.Sign(nr[i].z), p.y);
            }
            mesh.uv = uv;
            mesh.RecalculateTangents();
            uvMeshes[key] = mesh;
        }
        mf.sharedMesh = mesh;
    }

    // ------------------------------------------------------------------ dust

    static Material ParticleMaterial()
    {
        if (particleMat != null) return particleMat;
        Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
        particleMat = new Material(sh) { name = "Dust" };
        const int S = 64;
        var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color[S * S];
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float d = Vector2.Distance(new Vector2(x, y), new Vector2(S / 2f - 0.5f, S / 2f - 0.5f)) / (S / 2f);
                float a = Mathf.Clamp01(1f - d);
                px[y * S + x] = new Color(1f, 1f, 1f, a * a);
            }
        tex.SetPixels(px);
        tex.Apply();
        particleMat.SetTexture("_BaseMap", tex);
        particleMat.mainTexture = tex;
        // Transparent, additive-ish soft blending.
        particleMat.SetFloat("_Surface", 1f);
        particleMat.SetFloat("_Blend", 0f);
        particleMat.SetOverrideTag("RenderType", "Transparent");
        particleMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        particleMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
        particleMat.SetInt("_ZWrite", 0);
        particleMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        particleMat.renderQueue = 3000;
        return particleMat;
    }

    static ParticleSystem MakeSystem(string name, Transform parent)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = ParticleMaterial();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return ps;
    }

    void BuildDust()
    {
        // Floating motes over the whole house, catching the warm light.
        Bounds b = new Bounds(Vector3.zero, Vector3.zero);
        bool any = false;
        foreach (HidingSpot s in FindObjectsByType<HidingSpot>(FindObjectsSortMode.None))
        {
            if (!any) { b = new Bounds(s.transform.position, Vector3.one); any = true; }
            else b.Encapsulate(s.transform.position);
        }
        if (!any) b = new Bounds(Vector3.zero, new Vector3(40f, 1f, 40f));
        b.Expand(new Vector3(6f, 0f, 6f));

        ParticleSystem ps = MakeSystem("AmbientDust", transform);
        ps.transform.position = new Vector3(b.center.x, 1.6f, b.center.z);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(8f, 14f);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.08f);
        main.startColor = new Color(1f, 0.82f, 0.6f, 0.5f);
        main.maxParticles = 600;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.prewarm = true;
        var em = ps.emission;
        em.rateOverTime = 50f;
        var sh = ps.shape;
        sh.shapeType = ParticleSystemShapeType.Box;
        sh.scale = new Vector3(b.size.x, 2.6f, b.size.z);
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.12f;
        noise.frequency = 0.25f;
        noise.scrollSpeed = 0.1f;
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        ps.Play();

        // Puffs kicked up by the player's feet when running (emitted by hand in Update).
        puff = MakeSystem("RunDust", transform);
        var pm = puff.main;
        pm.loop = false;
        pm.playOnAwake = false;
        pm.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 0.9f);
        pm.startSpeed = new ParticleSystem.MinMaxCurve(0.3f, 0.9f);
        pm.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.5f);
        pm.startColor = new Color(0.75f, 0.62f, 0.5f, 0.35f);
        pm.gravityModifier = -0.05f;
        pm.simulationSpace = ParticleSystemSimulationSpace.World;
        pm.maxParticles = 200;
        var pem = puff.emission;
        pem.enabled = false;
        var psh = puff.shape;
        psh.shapeType = ParticleSystemShapeType.Hemisphere;
        psh.radius = 0.2f;
        var psz = puff.sizeOverLifetime;
        psz.enabled = true;
        psz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 1.6f));
        var pcol = puff.colorOverLifetime;
        pcol.enabled = true;
        var pg = new Gradient();
        pg.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                   new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        pcol.color = pg;
        puff.Play();
    }

    /// <summary>Exhaust smoke at a point (emitted by hand with Emit, world space so it trails behind).</summary>
    public static ParticleSystem MakeSmoke(Transform at)
    {
        ParticleSystem ps = MakeSystem("ExhaustSmoke", at);
        ps.transform.localPosition = Vector3.zero;
        ps.transform.rotation = Quaternion.LookRotation(-at.parent.right + Vector3.up * 0.3f);
        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.8f, 1.4f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 1.4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.45f);
        main.startColor = new Color(0.55f, 0.52f, 0.5f, 0.45f);
        main.gravityModifier = -0.08f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 300;
        var em = ps.emission;
        em.enabled = false;
        var sh = ps.shape;
        sh.shapeType = ParticleSystemShapeType.Cone;
        sh.angle = 18f;
        sh.radius = 0.05f;
        var sz = ps.sizeOverLifetime;
        sz.enabled = true;
        sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 2.4f));
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        // Grey smoke, not glowing: normal alpha blending instead of the additive dust look.
        var r = ps.GetComponent<ParticleSystemRenderer>();
        Material m = new Material(ParticleMaterial()) { name = "Smoke" };
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        r.sharedMaterial = m;
        ps.Play();
        return ps;
    }

    /// <summary>Slow glittering dust inside a window's beam of sunlight.</summary>
    public static void AddBeamDust(Transform parent, Vector3 localPos, Vector3 size)
    {
        ParticleSystem ps = MakeSystem("BeamDust", parent);
        ps.transform.localPosition = localPos;
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 8f);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.02f, 0.05f);
        main.startColor = new Color(1f, 0.85f, 0.55f, 0.9f);
        main.maxParticles = 120;
        main.prewarm = true;
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        var em = ps.emission;
        em.rateOverTime = 16f;
        var sh = ps.shape;
        sh.shapeType = ParticleSystemShapeType.Box;
        sh.scale = size;
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.06f;
        noise.frequency = 0.3f;
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.25f), new GradientAlphaKey(1f, 0.75f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        ps.Play();
    }

    void Update()
    {
        PlayerController p = PlayerController.Instance;
        if (p == null || puff == null || Time.deltaTime <= 0f) return;
        Vector3 pos = p.transform.position;
        float speed = (pos - lastPlayerPos).magnitude / Time.deltaTime;
        lastPlayerPos = pos;
        if (p.IsHidden || speed < 5f || speed > 40f) return; // walking, hidden, or a teleport
        puffTimer -= Time.deltaTime;
        if (puffTimer > 0f) return;
        puffTimer = 0.07f;
        var ep = new ParticleSystem.EmitParams { position = pos + Vector3.up * 0.05f, applyShapeToPosition = true };
        puff.Emit(ep, 2);
    }
}
