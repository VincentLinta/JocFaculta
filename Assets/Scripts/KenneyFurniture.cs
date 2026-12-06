using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Puts Kenney Furniture Kit models (Assets/Resources/KenneyFurniture) over the primitive furniture at runtime.
/// Visual only: the models get no colliders, and the primitives keep theirs (the grid, the clown's line of sight and
/// hiding all use colliders) with only their renderers switched off. Each model is fitted to the footprint of the
/// object it replaces and turned so its back is against the wall. Also puts small decorations (plants, books, a TV)
/// on top of tables and counters. Called from GridManager.Awake, before the outlines are built.
/// </summary>
public static class KenneyFurniture
{
    const string Folder = "KenneyFurniture/FBX format/";

    class Swap
    {
        public string model;
        public bool fitHeight;   // stretch to the object's height (tall things), otherwise keep proportions
        public bool tile;        // repeat along the long side instead of stretching one model
        public float minHeight;  // skip objects lower than this (e.g. the flat sink in the kitchen counter)
        public float yawFix;     // the model's own turn: its back must point to +Z after this (the toilet comes turned)
        public Swap(string m, bool fit = false, bool tile = false, float minH = 0f, float fix = 0f) { model = m; fitHeight = fit; this.tile = tile; minHeight = minH; yawFix = fix; }
    }

    static readonly Dictionary<string, Swap> props = new Dictionary<string, Swap>
    {
        { "OldSofa",     new Swap("loungeSofa") },
        { "Bed_Torn",    new Swap("bedSingle") },
        { "Toilet",      new Swap("toilet", true, false, 0f, 90f) },
        { "Sink",        new Swap("bathroomSink", true, false, 0.5f) },
        { "Bathtub",     new Swap("bathtub", true) },
        { "Stove",       new Swap("kitchenStove", true) },
        { "Counter",     new Swap("kitchenCabinet", true, true) },
        { "Nightstand",  new Swap("sideTableDrawers", true) },
        { "SideTable",   new Swap("sideTableDrawers", true) },
        { "Shelf",       new Swap("bookcaseOpen", true, true) },
        { "BrokenChair", new Swap("chair") },
        { "Rug",         new Swap("rugRectangle") },
    };

    static readonly Dictionary<string, GameObject> prefabs = new Dictionary<string, GameObject>();
    static readonly Dictionary<string, Bounds> modelBounds = new Dictionary<string, Bounds>();
    static readonly List<Vector3> tops = new List<Vector3>(); // free table tops for decorations
    static int swapped;

    public static GameObject Prefab(string name)
    {
        if (prefabs.TryGetValue(name, out GameObject p) && p != null) return p; // (unloaded after a scene reload)
        p = Resources.Load<GameObject>(Folder + name);
        if (p == null) Debug.LogWarning("[Kenney] Missing model " + name);
        prefabs[name] = p;
        return p;
    }

    public static void Apply()
    {
        if (Prefab("chair") == null) return; // kit not in Resources: keep the primitives
        swapped = 0;
        tops.Clear();

        var lamps = new List<Vector3>();
        var bathroom = new List<Vector3>();
        var targets = new List<(Transform t, Swap s)>();
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (t.name.StartsWith("TableLamp")) lamps.Add(t.position);
            if (t.name == "Bathtub" || t.name == "Toilet") bathroom.Add(t.position);
            if (props.TryGetValue(t.name, out Swap s) && t.GetComponentInParent<HidingSpot>() == null) targets.Add((t, s));
        }
        foreach (var (t, s) in targets) Replace(t, s, false);

        // Hiding spots: their visual is built on the spot itself, front (where you get in) on local +Z.
        foreach (HidingSpot spot in Object.FindObjectsByType<HidingSpot>(FindObjectsSortMode.None))
        {
            Swap s = null;
            switch (spot.spotType)
            {
                case HidingSpot.SpotType.Wardrobe: s = new Swap("bookcaseClosedDoors", true); break;
                case HidingSpot.SpotType.UnderBed: s = new Swap("bedDouble"); break;
                case HidingSpot.SpotType.UnderTable: s = new Swap("tableCloth", true); break;
                case HidingSpot.SpotType.Curtain:
                    foreach (Vector3 b in bathroom)
                        if ((b - spot.transform.position).sqrMagnitude < 36f) { s = new Swap("showerRound", true); break; }
                    break;
            }
            if (s != null) Replace(spot.transform, s, true);
        }

        // Decorations on free table tops (none where a table lamp already stands).
        string[] decor = { "plantSmall1", "books", "plantSmall2", "radio", "plantSmall3", "televisionVintage" };
        int d = 0;
        foreach (Vector3 top in tops)
        {
            bool lamp = false;
            foreach (Vector3 l in lamps) if ((new Vector2(l.x - top.x, l.z - top.z)).sqrMagnitude < 0.5f) lamp = true;
            if (lamp) continue;
            GameObject p = Prefab(decor[d++ % decor.Length]);
            if (p == null) continue;
            GameObject g = Object.Instantiate(p);
            g.name = "KenneyDecor_" + p.name;
            Strip(g);
            g.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            float k = 0.35f / Mathf.Max(0.01f, Size(g).size.y); // ~35 cm tall
            g.transform.localScale = Vector3.one * Mathf.Clamp(k, 0.2f, 3f);
            Bounds b = Size(g);
            g.transform.position += new Vector3(top.x - b.center.x, top.y - b.min.y, top.z - b.center.z);
        }
        Physics.SyncTransforms();
        Debug.Log("[Kenney] Replaced " + swapped + " objects with Kenney models.");
    }

    /// <summary>Removes everything from a model that is not a renderer (colliders, imported cameras / lights).</summary>
    static void Strip(GameObject g)
    {
        foreach (Collider c in g.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
        foreach (Camera c in g.GetComponentsInChildren<Camera>(true)) Object.Destroy(c.gameObject);
        foreach (Light l in g.GetComponentsInChildren<Light>(true)) Object.Destroy(l.gameObject);
        foreach (MeshRenderer r in g.GetComponentsInChildren<MeshRenderer>(true))
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            r.receiveShadows = true;
            Material[] ms = r.sharedMaterials;
            for (int i = 0; i < ms.Length; i++) ms[i] = Tinted(ms[i]);
            r.sharedMaterials = ms;
        }
    }

    static readonly Dictionary<Material, Material> tinted = new Dictionary<Material, Material>();

    /// <summary>
    /// The kit's colors are very pale (they look white under the sunset light): darker, richer copies,
    /// deep red carpets and warmer wood. Shared per source material.
    /// </summary>
    static Material Tinted(Material src)
    {
        if (src == null) return null;
        if (tinted.TryGetValue(src, out Material m) && m != null) return m;
        m = new Material(src) { name = src.name + "_Tinted" };
        string n = src.name.ToLowerInvariant();
        Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.color;
        if (n == "carpet") c = new Color(0.5f, 0.1f, 0.1f);
        else if (n == "carpetdarker") c = new Color(0.32f, 0.06f, 0.07f);
        else if (n.StartsWith("wood")) c = new Color(0.55f, 0.36f, 0.22f) * (n.Contains("dark") ? 0.65f : 1f);
        else c = new Color(c.r * 0.8f, c.g * 0.78f, c.b * 0.76f, c.a);
        c.a = 1f;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        m.color = c;
        tinted[src] = m;
        return m;
    }

    static Bounds Size(GameObject g)
    {
        var rs = g.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return new Bounds(g.transform.position, Vector3.zero);
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return b;
    }

    /// <summary>The model's size and center when standing unrotated at the origin with scale 1.</summary>
    static bool ModelBounds(string name, float yawFix, out Bounds b)
    {
        string key = name + "@" + yawFix;
        if (modelBounds.TryGetValue(key, out b)) return true;
        GameObject p = Prefab(name);
        if (p == null) return false;
        GameObject g = Object.Instantiate(p, Vector3.zero, Quaternion.Euler(0f, yawFix, 0f));
        b = Size(g);
        Object.DestroyImmediate(g);
        modelBounds[key] = b;
        return b.size.x > 0.0001f && b.size.z > 0.0001f;
    }

    static void Replace(Transform target, Swap s, bool isSpot)
    {
        var renderers = new List<MeshRenderer>();
        foreach (MeshRenderer r in target.GetComponentsInChildren<MeshRenderer>())
            if (r.enabled && !r.name.StartsWith("Outline")) renderers.Add(r);
        if (renderers.Count == 0) return;
        if (!ModelBounds(s.model, s.yawFix, out Bounds mb)) return;

        // Frame: groups and spots have their own yaw with the back on local -Z; single boxes use the world axes.
        bool grouped = isSpot || target.childCount > 0;
        Quaternion frame = grouped ? Quaternion.Euler(0f, target.eulerAngles.y, 0f) : Quaternion.identity;
        Quaternion inv = Quaternion.Inverse(frame);
        Vector3 min = Vector3.one * float.MaxValue, max = Vector3.one * float.MinValue;
        foreach (MeshRenderer r in renderers)
        {
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            Bounds lb = mf.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 f = inv * r.transform.TransformPoint(c);
                min = Vector3.Min(min, f);
                max = Vector3.Max(max, f);
            }
        }
        Vector3 size = max - min;
        if (size.y < s.minHeight || size.x < 0.05f || size.z < 0.05f) return;
        Vector3 center = frame * ((min + max) * 0.5f);
        float floor = min.y;

        // Back direction (frame space): -Z for groups/spots, the side nearest a wall for loose boxes.
        Vector3 backF;
        if (grouped) backF = Vector3.back;
        else backF = NearestWall(target, center, size);

        // Yaw the model so its back (+Z for Kenney) points at backF.
        float yaw = Mathf.Atan2(backF.x, backF.z) * Mathf.Rad2Deg;
        bool across = Mathf.Abs(backF.x) > 0.5f; // model X runs along frame Z
        float lenX = across ? size.z : size.x;   // target length along the model's X axis
        float lenZ = across ? size.x : size.z;

        int count = 1;
        if (s.tile)
        {
            float hScale = size.y / mb.size.y;
            count = Mathf.Clamp(Mathf.RoundToInt(lenX / (mb.size.x * hScale)), 1, 12);
        }
        float pieceX = lenX / count;
        Vector3 scale = new Vector3(pieceX / mb.size.x, 1f, lenZ / mb.size.z);
        scale.y = s.fitHeight ? size.y / mb.size.y : (scale.x + scale.z) * 0.5f;

        Quaternion rot = frame * Quaternion.Euler(0f, yaw, 0f);
        Vector3 along = rot * Vector3.right;
        // A model turned by 90 degrees has its own X and Z swapped relative to the fitted footprint.
        bool swapXZ = Mathf.Abs(Mathf.DeltaAngle(s.yawFix, 90f)) < 1f || Mathf.Abs(Mathf.DeltaAngle(s.yawFix, -90f)) < 1f;
        Vector3 modelScale = swapXZ ? new Vector3(scale.z, scale.y, scale.x) : scale;
        Transform parent = Uniform(target.lossyScale) ? target : target.parent;
        var holder = new GameObject("KenneyVisual");
        holder.transform.SetParent(parent, true);
        for (int i = 0; i < count; i++)
        {
            GameObject g = Object.Instantiate(Prefab(s.model), holder.transform);
            g.name = s.model;
            Strip(g);
            g.transform.rotation = rot * Quaternion.Euler(0f, s.yawFix, 0f);
            g.transform.localScale = Vector3.Scale(modelScale, Inverse(holder.transform.lossyScale));
            Bounds b = Size(g);
            Vector3 want = center + along * ((i + 0.5f) * pieceX - lenX * 0.5f);
            g.transform.position += new Vector3(want.x - b.center.x, floor - b.min.y, want.z - b.center.z);
        }

        foreach (MeshRenderer r in renderers) r.enabled = false;
        swapped++;

        if (target.name == "Nightstand" || target.name == "SideTable")
            tops.Add(new Vector3(center.x, floor + size.y, center.z));
        else if (target.name == "Counter" && lenX > 2f)
            tops.Add(new Vector3(center.x, floor + size.y, center.z) + along * (lenX * 0.5f - 0.4f));
    }

    static bool Uniform(Vector3 s) => Mathf.Abs(s.x - s.y) < 0.01f && Mathf.Abs(s.y - s.z) < 0.01f;
    static Vector3 Inverse(Vector3 s) => new Vector3(1f / s.x, 1f / s.y, 1f / s.z);

    /// <summary>World direction (one of the 4 axes) from the object to the closest wall or furniture behind it.</summary>
    static Vector3 NearestWall(Transform target, Vector3 center, Vector3 size)
    {
        Vector3[] dirs = { Vector3.forward, Vector3.back, Vector3.right, Vector3.left };
        Vector3 best = Vector3.back;
        float bestGap = float.MaxValue;
        Vector3 from = new Vector3(center.x, 0.5f, center.z);
        foreach (Vector3 d in dirs)
        {
            float half = Mathf.Abs(d.x) > 0.5f ? size.x * 0.5f : size.z * 0.5f;
            foreach (RaycastHit h in Physics.RaycastAll(from, d, 12f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.transform.IsChildOf(target) || target.IsChildOf(h.transform)) continue;
                float gap = h.distance - half;
                if (gap < bestGap) { bestGap = gap; best = d; }
            }
        }
        return best;
    }
}
