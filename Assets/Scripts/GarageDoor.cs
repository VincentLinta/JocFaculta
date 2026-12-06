using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The garage gate: a sectional door (ribbed steel panels, a row of small windows, rubber seal) that runs in side tracks
/// curving up to rails under the ceiling, with an opener motor, an amber warning beacon, hazard stripes on the floor,
/// a real opening in the wall behind it and a driveway outside. Built by LevelTweaks at load.
/// Open() plays the opening: the panels ride up the tracks and slide back under the ceiling while the beacon flashes.
/// Decoration only (no colliders), except one invisible blocker that keeps the opening shut for the grid and line of sight.
/// </summary>
public class GarageDoor : MonoBehaviour
{
    public static GarageDoor Instance { get; private set; }

    const int PanelCount = 6;
    const float TrackRadius = 0.38f;

    float gx, faceZ, width, height, bottom;
    readonly List<Transform> panels = new List<Transform>();
    Light beacon;
    Renderer beaconLamp;
    Material beaconOn, beaconOff;
    GameObject gapGlow;
    BoxCollider blocker;
    public bool IsOpen { get; private set; }

    float PanelH => (height - bottom) / PanelCount;
    float VerticalLen => height - bottom - TrackRadius;      // straight part of the side track
    float ArcLen => Mathf.PI * 0.5f * TrackRadius;           // the quarter curve at the top

    // ------------------------------------------------------------------ build

    public static GarageDoor Build(float centerX, float wallFaceZ, float wallCenterZ, float doorWidth, float doorHeight)
    {
        var root = new GameObject("GarageGate");
        var d = root.AddComponent<GarageDoor>();
        d.gx = centerX;
        d.faceZ = wallFaceZ;
        d.width = doorWidth;
        d.height = doorHeight;
        d.bottom = 0.02f;
        d.BuildAll(wallCenterZ);
        Instance = d;
        return d;
    }

    static Material Mat(Color c, bool unlit = false, float smooth = 0.35f, float metal = 0f)
    {
        Shader s = Shader.Find(unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit");
        var m = new Material(s) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (!unlit && m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (!unlit && m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metal);
        return m;
    }

    static Transform Box(string name, Transform parent, Vector3 localPos, Vector3 scale, Material mat, Quaternion? rot = null)
    {
        GameObject b = GameObject.CreatePrimitive(PrimitiveType.Cube);
        b.name = name;
        Object.Destroy(b.GetComponent<Collider>());
        b.transform.SetParent(parent, false);
        b.transform.localPosition = localPos;
        b.transform.localRotation = rot ?? Quaternion.identity;
        b.transform.localScale = scale;
        b.GetComponent<Renderer>().sharedMaterial = mat;
        return b.transform;
    }

    static Material FindSceneMaterial(string name)
    {
        foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
            if (r.sharedMaterial != null && r.sharedMaterial.name == name) return r.sharedMaterial;
        return null;
    }

    void BuildAll(float wallCenterZ)
    {
        Material steel = Mat(new Color(0.78f, 0.8f, 0.82f), false, 0.45f, 0.35f);
        Material steelDark = Mat(new Color(0.5f, 0.52f, 0.55f), false, 0.4f, 0.4f);
        Material groove = Mat(new Color(0.32f, 0.33f, 0.36f), false, 0.3f, 0.3f);
        Material rubber = Mat(new Color(0.05f, 0.05f, 0.05f), false, 0.1f);
        Material glass = Mat(new Color(0.75f, 0.85f, 0.95f) * 1.4f, true);
        Material rail = Mat(new Color(0.22f, 0.22f, 0.24f), false, 0.5f, 0.6f);
        Material yellow = Mat(new Color(0.95f, 0.72f, 0.08f), false, 0.3f);
        Material black = Mat(new Color(0.06f, 0.06f, 0.06f), false, 0.2f);
        Material frame = Mat(new Color(0.18f, 0.18f, 0.2f), false, 0.35f, 0.3f);
        beaconOff = Mat(new Color(0.45f, 0.25f, 0.05f), false, 0.6f);
        beaconOn = Mat(new Color(1f, 0.55f, 0.08f) * 3f, true);
        Material daylight = Mat(new Color(1f, 0.85f, 0.6f) * 1.6f, true);

        Transform t = transform;
        float z = faceZ - 0.08f;          // door plane, just inside the wall
        float halfW = width * 0.5f;

        // Frame around the opening (steel jambs and header, slightly proud of the wall).
        Box("JambL", t, new Vector3(gx - halfW - 0.07f, height * 0.5f, faceZ - 0.02f), new Vector3(0.14f, height, 0.1f), frame);
        Box("JambR", t, new Vector3(gx + halfW + 0.07f, height * 0.5f, faceZ - 0.02f), new Vector3(0.14f, height, 0.1f), frame);
        Box("Header", t, new Vector3(gx, height + 0.08f, faceZ - 0.02f), new Vector3(width + 0.28f, 0.16f, 0.1f), frame);

        // Door panels (built closed; Open() moves them along the track).
        float ph = PanelH;
        for (int i = 0; i < PanelCount; i++)
        {
            var p = new GameObject("Panel" + i).transform;
            p.SetParent(t, false);
            Box("Slab", p, Vector3.zero, new Vector3(width, ph - 0.015f, 0.05f), steel);
            // Two horizontal ribs on the inside face of every panel.
            Box("Rib", p, new Vector3(0f, ph * 0.18f, -0.03f), new Vector3(width - 0.08f, 0.025f, 0.012f), groove);
            Box("Rib", p, new Vector3(0f, -ph * 0.18f, -0.03f), new Vector3(width - 0.08f, 0.025f, 0.012f), groove);
            // Hinges at the joints.
            foreach (float hx in new[] { -halfW * 0.66f, 0f, halfW * 0.66f })
                Box("Hinge", p, new Vector3(hx, ph * 0.5f - 0.02f, -0.04f), new Vector3(0.1f, 0.06f, 0.02f), steelDark);
            // Roller brackets at both ends.
            Box("Roller", p, new Vector3(-halfW + 0.03f, 0f, -0.05f), new Vector3(0.05f, 0.08f, 0.05f), rail);
            Box("Roller", p, new Vector3(halfW - 0.03f, 0f, -0.05f), new Vector3(0.05f, 0.08f, 0.05f), rail);
            if (i == PanelCount - 2)
            {
                // A row of small windows.
                for (int w = 0; w < 4; w++)
                {
                    float wx = -halfW + width * (w + 0.5f) / 4f;
                    Box("WindowFrame", p, new Vector3(wx, 0f, -0.028f), new Vector3(width * 0.17f, ph * 0.5f, 0.012f), black);
                    Box("Window", p, new Vector3(wx, 0f, -0.035f), new Vector3(width * 0.15f, ph * 0.4f, 0.01f), glass);
                }
            }
            if (i == 0)
            {
                Box("Seal", p, new Vector3(0f, -ph * 0.5f + 0.015f, 0f), new Vector3(width, 0.03f, 0.07f), rubber);
                Box("Handle", p, new Vector3(0f, -ph * 0.1f, -0.06f), new Vector3(0.36f, 0.05f, 0.05f), black);
                Box("Lock", p, new Vector3(halfW * 0.6f, 0f, -0.035f), new Vector3(0.08f, 0.08f, 0.02f), steelDark);
            }
            panels.Add(p);
        }
        PlacePanels(0f);

        // Side tracks: vertical rails, the curve at the top, rails back along the ceiling.
        float back = PanelCount * ph + 0.3f;
        foreach (float side in new[] { -1f, 1f })
        {
            float rx = gx + side * (halfW + 0.04f);
            float vLen = VerticalLen;
            Box("TrackV", t, new Vector3(rx, bottom + vLen * 0.5f, z - 0.05f), new Vector3(0.05f, vLen, 0.07f), rail);
            for (int k = 0; k < 4; k++)
            {
                float a = (k + 0.5f) / 4f * Mathf.PI * 0.5f;
                Vector3 c = new Vector3(rx, bottom + vLen + TrackRadius * Mathf.Sin(a), z - 0.05f - TrackRadius * (1f - Mathf.Cos(a)));
                Box("TrackCurve", t, c, new Vector3(0.05f, ArcLen / 4f + 0.02f, 0.07f), rail, Quaternion.Euler(-a * Mathf.Rad2Deg, 0f, 0f));
            }
            float hy = bottom + vLen + TrackRadius;
            Box("TrackH", t, new Vector3(rx, hy + 0.0f, z - TrackRadius - back * 0.5f), new Vector3(0.05f, 0.07f, back), rail);
            Box("Hanger", t, new Vector3(rx, hy + 0.25f, z - TrackRadius - back + 0.1f), new Vector3(0.04f, 0.5f, 0.04f), rail);
        }

        // Opener: a center rail to a motor box hanging from the ceiling, arm down to the top panel.
        float topY = bottom + VerticalLen + TrackRadius + 0.12f;
        Box("OpenerRail", t, new Vector3(gx, topY, z - (back + 0.3f) * 0.5f), new Vector3(0.06f, 0.05f, back + 0.3f), rail);
        Box("OpenerMotor", t, new Vector3(gx, topY - 0.05f, z - back - 0.35f), new Vector3(0.42f, 0.2f, 0.5f), steelDark);
        Box("OpenerLight", t, new Vector3(gx, topY - 0.16f, z - back - 0.35f), new Vector3(0.3f, 0.02f, 0.36f), Mat(new Color(1f, 0.95f, 0.85f) * 1.2f, true));

        // Amber beacon above the door (flashes while the door moves).
        beaconLamp = Box("Beacon", t, new Vector3(gx + halfW - 0.25f, height + 0.3f, faceZ - 0.1f), new Vector3(0.16f, 0.14f, 0.16f), beaconOff).GetComponent<Renderer>();
        Box("BeaconBase", t, new Vector3(gx + halfW - 0.25f, height + 0.2f, faceZ - 0.1f), new Vector3(0.2f, 0.05f, 0.2f), black);
        var bl = new GameObject("BeaconLight");
        bl.transform.SetParent(t, false);
        bl.transform.position = new Vector3(gx + halfW - 0.25f, height + 0.3f, faceZ - 0.4f);
        beacon = bl.AddComponent<Light>();
        beacon.type = LightType.Point;
        beacon.color = new Color(1f, 0.55f, 0.1f);
        beacon.range = 7f;
        beacon.intensity = 0f;
        beacon.shadows = LightShadows.None;

        // Hazard stripes on the floor in front of the door (inside).
        int stripes = 10;
        for (int i = 0; i < stripes; i++)
        {
            float sx = gx - halfW + width * (i + 0.5f) / stripes;
            Box("Hazard", t, new Vector3(sx, 0.012f, z - 0.35f), new Vector3(width / stripes * 0.5f, 0.004f, 0.4f), i % 2 == 0 ? yellow : black,
                Quaternion.Euler(0f, 35f, 0f));
        }
        Box("HazardEdge", t, new Vector3(gx, 0.011f, z - 0.35f), new Vector3(width, 0.003f, 0.44f), black);

        // Daylight leaking under the closed door.
        gapGlow = Box("DaylightGap", t, new Vector3(gx, 0.012f, z - 0.06f), new Vector3(width - 0.1f, 0.004f, 0.1f), daylight).gameObject;

        // The opening in the wall behind the door, a lintel above it, and the driveway outside.
        CutWall(wallCenterZ);
        Material concrete = FindSceneMaterial("HS_FloorConcrete") ?? Mat(new Color(0.45f, 0.45f, 0.43f));
        float outZ = wallCenterZ + 0.15f;
        Box("Apron", t, new Vector3(gx, -0.07f, outZ + 1.5f), new Vector3(width + 1.2f, 0.18f, 3f), concrete);
        Box("Driveway", t, new Vector3(gx, -0.075f, outZ + 3f + 30f), new Vector3(width + 0.4f, 0.17f, 60f), concrete);
        // Grass far beyond the yard, so the driveway never runs into the void.
        Material grass = FindSceneMaterial("HS_Outside");
        if (grass != null) Box("FarGround", t, new Vector3(0f, -0.2f, 5f), new Vector3(260f, 0.02f, 260f), grass);
        foreach (float side in new[] { -1f, 1f })
        {
            // Outside wall lamps on both sides of the opening.
            Vector3 lp = new Vector3(gx + side * (halfW + 0.55f), 2.05f, outZ + 0.12f);
            Box("WallLamp", t, lp, new Vector3(0.16f, 0.24f, 0.14f), Mat(new Color(1f, 0.85f, 0.55f) * 2.2f, true));
            Box("WallLampCap", t, lp + Vector3.up * 0.14f, new Vector3(0.22f, 0.04f, 0.2f), black);
            var lg = new GameObject("WallLampLight");
            lg.transform.SetParent(t, false);
            lg.transform.position = lp + Vector3.forward * 0.35f;
            Light l = lg.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1f, 0.72f, 0.42f);
            l.range = 5f;
            l.intensity = 1.6f;
            l.shadows = LightShadows.None;
        }

        // Invisible blocker: the grid scan and the clown's line of sight see a closed wall here.
        blocker = gameObject.AddComponent<BoxCollider>();
        blocker.center = new Vector3(gx, height * 0.5f, wallCenterZ);
        blocker.size = new Vector3(width, height, 0.3f);
    }

    /// <summary>Cuts the gap for the door out of the wall line (and its baseboard), with a lintel above the gap.</summary>
    void CutWall(float wallZ)
    {
        float x0 = gx - width * 0.5f, x1 = gx + width * 0.5f;
        foreach (Transform w in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude))
        {
            if (w == transform || w.IsChildOf(transform)) continue;
            bool wall = w.name.StartsWith("Wall_WingNorth");
            bool baseboard = w.name == "Baseboard";
            if (!wall && !baseboard) continue;
            Renderer r = w.GetComponent<Renderer>();
            if (r == null || !r.enabled) continue;
            Bounds b = r.bounds;
            if (b.size.x < b.size.z) continue;
            if (Mathf.Abs(b.center.z - wallZ) > 0.4f) continue;
            if (b.min.x >= x0 || b.max.x <= x1) continue;
            Piece(w, b, b.min.x, x0, b.min.y, b.max.y);
            Piece(w, b, x1, b.max.x, b.min.y, b.max.y);
            if (wall && b.max.y > height) Piece(w, b, x0, x1, height, b.max.y); // lintel
            w.gameObject.SetActive(false);
        }
    }

    static void Piece(Transform src, Bounds b, float fx, float tx, float fy, float ty)
    {
        if (tx - fx < 0.05f || ty - fy < 0.02f) return;
        Transform n = Object.Instantiate(src.gameObject, src.parent).transform;
        n.name = src.name;
        n.gameObject.SetActive(true);
        n.position = new Vector3((fx + tx) * 0.5f, (fy + ty) * 0.5f, src.position.z);
        Vector3 sc = src.localScale;
        sc.x *= (tx - fx) / b.size.x;
        sc.y *= (ty - fy) / b.size.y;
        n.localScale = sc;
    }

    // ------------------------------------------------------------------ motion

    /// <summary>Puts every panel on the track. open = 0 closed, 1 fully up under the ceiling.</summary>
    void PlacePanels(float open)
    {
        float ph = PanelH;
        float travel = VerticalLen + ArcLen + 0.05f;
        float z = faceZ - 0.08f;
        for (int i = 0; i < panels.Count; i++)
        {
            float s = (i + 0.5f) * ph + open * travel; // distance of the panel's center along the track
            Vector3 pos;
            float tilt;
            float vLen = VerticalLen;
            if (s <= vLen)
            {
                pos = new Vector3(gx, bottom + s, z);
                tilt = 0f;
            }
            else if (s <= vLen + ArcLen)
            {
                float a = (s - vLen) / TrackRadius;
                pos = new Vector3(gx, bottom + vLen + TrackRadius * Mathf.Sin(a), z - TrackRadius * (1f - Mathf.Cos(a)));
                tilt = a * Mathf.Rad2Deg;
            }
            else
            {
                pos = new Vector3(gx, bottom + vLen + TrackRadius, z - TrackRadius - (s - vLen - ArcLen));
                tilt = 90f;
            }
            panels[i].position = pos;
            panels[i].rotation = Quaternion.Euler(-tilt, 0f, 0f);
        }
    }

    public IEnumerator Open(float seconds = 2.4f)
    {
        if (IsOpen) yield break;
        if (blocker != null) blocker.enabled = false;
        AudioManager.Play(AudioManager.Sfx.Rustle);
        for (float t = 0f; t < seconds; t += Time.deltaTime)
        {
            float k = t / seconds;
            PlacePanels(k < 0.08f ? 0f : Mathf.SmoothStep(0f, 1f, (k - 0.08f) / 0.92f));
            Flash(t);
            if (gapGlow != null && k > 0.1f) gapGlow.SetActive(false);
            yield return null;
        }
        PlacePanels(1f);
        IsOpen = true;
        StartCoroutine(FlashTail(seconds)); // keeps flashing a moment while the car already starts
    }

    IEnumerator FlashTail(float t0)
    {
        for (float t = 0f; t < 1.5f; t += Time.deltaTime) { Flash(t + t0); yield return null; }
        beacon.intensity = 0f;
        beaconLamp.sharedMaterial = beaconOff;
    }

    void Flash(float t)
    {
        bool on = Mathf.Repeat(t, 0.5f) < 0.25f;
        beacon.intensity = on ? 3.5f : 0f;
        beaconLamp.sharedMaterial = on ? beaconOn : beaconOff;
    }

    void OnDestroy() { if (Instance == this) Instance = null; }
}
