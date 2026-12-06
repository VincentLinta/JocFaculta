using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Escape by car. Two special items are hidden in the cabinets: the CAR KEY and the GARAGE REMOTE.
/// They are normal cards (they take the card slot): the player carries them to the old car in the garage and presses E to leave them there.
/// Items can only be left in the car during the hiding phase (before the clown arrives), and they stay in the car between rounds.
/// When both are in, the player drives away: the gate rolls up, the car drives out and the player survives the round.
/// The car is gone after that (it can be used once per game).
/// All state is static and cleared when a match starts (SearchableSpawner.Spawn).
/// Network: the host keeps the delivered items (sent to the others in MatchNet.CarFlags); the getaway plays on every screen.
/// </summary>
public static class CarEscape
{
    public const float ReachDistance = 2.2f; // how close to the car (world units) the player must stand to use E

    public static bool KeyDelivered { get; private set; }
    public static bool RemoteDelivered { get; private set; }
    public static bool Running { get; private set; }
    /// <summary>True once the car has driven away (it is gone for the rest of the game).</summary>
    public static bool Used { get; private set; }
    public static bool BothDelivered => KeyDelivered && RemoteDelivered;
    /// <summary>The player in the car while it drives away.</summary>
    public static PlayerController Driver { get; private set; }
    /// <summary>The car (null once it is gone).</summary>
    public static Transform CarTransform => GetCar();

    static Transform car;
    static Bounds carBounds;
    static bool boundsReady;

    public static void Reset()
    {
        KeyDelivered = RemoteDelivered = Running = Used = false;
        Driver = null;
        searchedFind = false;
        outlineParts.Clear();
        outlineOn = false;
        car = null;
        boundsReady = false;
    }

    /// <summary>The car exists (the garage was built by LevelTweaks). Without it the two items are not spawned.</summary>
    public static bool Exists => LevelTweaks.HasGate && GetCar() != null;

    static bool searchedFind;

    static Transform GetCar()
    {
        if (Used) return null;
        if (car == null)
        {
            if (searchedFind) return null; // looked once, there is no car: do not search every frame
            searchedFind = true;
            GameObject go = GameObject.Find("OldCar");
            car = go != null ? go.transform : null;
            boundsReady = false;
        }
        if (car != null && !boundsReady)
        {
            Renderer[] rs = car.GetComponentsInChildren<Renderer>();
            if (rs.Length > 0)
            {
                carBounds = rs[0].bounds;
                foreach (Renderer r in rs) carBounds.Encapsulate(r.bounds);
                boundsReady = true;
            }
        }
        return car;
    }

    /// <summary>True if the player stands next to the car.</summary>
    public static bool IsNear(PlayerController p)
    {
        if (p == null || Running || GetCar() == null || !boundsReady) return false;
        Vector3 pt = p.transform.position;
        pt.y = carBounds.center.y;
        return carBounds.SqrDistance(pt) <= ReachDistance * ReachDistance;
    }

    // ------------------------------------------------------------------ yellow highlight

    static readonly List<GameObject> outlineParts = new List<GameObject>();
    static Material outlineMat;
    static bool outlineOn;
    static readonly Color OutlineColor = new Color(1f, 0.92f, 0.2f);
    const float OutlineGrow = 0.07f; // world units

    /// <summary>
    /// During the hiding phase the car glows yellow while the player carries the car key or the garage remote
    /// (brighter when he stands next to it).
    /// </summary>
    public static void UpdateHighlight(PlayerController p)
    {
        GameManager gm = GameManager.Instance;
        bool carrying = p != null && !p.IsHidden && (p.HasCarKey || p.HasGarageRemote);
        bool on = !Running && !Used && carrying && gm != null && gm.InHidingPhase && GetCar() != null;
        if (on)
        {
            BuildOutline();
            if (outlineMat != null)
            {
                bool near = CanDeliver(p);
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * (near ? 6f : 2.5f));
                Color c = OutlineColor * Mathf.Lerp(near ? 1.6f : 0.9f, near ? 3f : 1.6f, pulse); // HDR: blooms
                c.a = 1f;
                outlineMat.color = c;
                if (outlineMat.HasProperty("_BaseColor")) outlineMat.SetColor("_BaseColor", c);
            }
        }
        if (on == outlineOn) return;
        outlineOn = on;
        foreach (GameObject go in outlineParts) if (go) go.SetActive(on);
    }

    static void BuildOutline()
    {
        if (outlineParts.Count > 0 && outlineParts[0] != null) return;
        outlineParts.Clear();
        Transform c = GetCar();
        if (c == null) return;
        if (outlineMat == null)
        {
            Shader s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Unlit/Color");
            outlineMat = new Material(s) { name = "CarOutline (runtime)" };
            if (outlineMat.HasProperty("_Cull")) outlineMat.SetFloat("_Cull", 1f); // back faces only = inside-out shell
        }
        foreach (MeshFilter mf in c.GetComponentsInChildren<MeshFilter>())
        {
            if (mf.sharedMesh == null || mf.GetComponent<MeshRenderer>() == null) continue;
            var go = new GameObject("CarOutline");
            go.transform.SetParent(mf.transform, false);
            Vector3 sc = mf.transform.lossyScale;
            go.transform.localScale = new Vector3(
                1f + OutlineGrow * 2f / Mathf.Max(0.01f, Mathf.Abs(sc.x)),
                1f + OutlineGrow * 2f / Mathf.Max(0.01f, Mathf.Abs(sc.y)),
                1f + OutlineGrow * 2f / Mathf.Max(0.01f, Mathf.Abs(sc.z)));
            go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = outlineMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            go.SetActive(false);
            outlineParts.Add(go);
        }
        outlineOn = false;
    }

    /// <summary>E at the car while carrying the key and / or the remote.</summary>
    public static bool CanDeliver(PlayerController p)
    {
        GameManager gm = GameManager.Instance;
        return p != null && !p.IsHidden && gm != null && gm.InHidingPhase && (p.HasCarKey || p.HasGarageRemote) && IsNear(p);
    }

    /// <summary>True when the item the player carries is the last one the car needs (E drives away).</summary>
    public static bool WouldComplete(PlayerController p) =>
        p != null && ((p.HasCarKey && RemoteDelivered) || (p.HasGarageRemote && KeyDelivered));

    /// <summary>Host: a player left the car key / garage remote in the car (they already gave up the card).</summary>
    public static void ServerDeliver(PlayerController p, CardType item)
    {
        GameManager gm = GameManager.Instance;
        if (p == null || Running || Used || gm == null || !gm.InHidingPhase) return;
        string left;
        if (item == CardType.CarKey) { KeyDelivered = true; left = "CAR KEY"; }
        else if (item == CardType.GarageRemote) { RemoteDelivered = true; left = "GARAGE REMOTE"; }
        else return;

        if (BothDelivered)
        {
            NetFx.Toast("Car key and garage remote are in the car - get ready to drive out!", CardInfo.Tint(CardType.CarKey), 3f, p);
            if (MatchNet.Instance != null) MatchNet.Instance.CarRunRpc(p.OwnerClientId);
            else StartRun(p);
        }
        else
        {
            string missing = KeyDelivered ? "the GARAGE REMOTE" : "the CAR KEY";
            NetFx.Toast($"{p.DisplayName} left the {left} in the car. Find {missing} too.", CardInfo.Tint(CardType.CarKey), 4f);
        }
    }

    /// <summary>Every screen: the car drives away with this player in it.</summary>
    public static void StartRun(PlayerController driver)
    {
        GameManager gm = GameManager.Instance;
        if (gm == null || Running || driver == null) return;
        gm.StartCoroutine(Run(driver)); // not on the player: his coroutines stop when the next round starts
    }

    const byte CKey = 1, CRemote = 2, CUsed = 4;

    /// <summary>Host: the delivered items for the other players.</summary>
    public static void WriteNet(MatchNet net)
    {
        byte f = (byte)((KeyDelivered ? CKey : 0) | (RemoteDelivered ? CRemote : 0) | (Used ? CUsed : 0));
        if (net.CarFlags.Value != f) net.CarFlags.Value = f;
    }

    /// <summary>Other players: the delivered items from the host.</summary>
    public static void ReadNet(MatchNet net)
    {
        byte f = net.CarFlags.Value;
        KeyDelivered = (f & CKey) != 0;
        RemoteDelivered = (f & CRemote) != 0;
        if ((f & CUsed) != 0) Used = true;
    }

    /// <summary>
    /// The getaway: the garage door rides up its tracks (beacon flashing), the engine starts (headlights, exhaust, the car
    /// shakes), then the car drives out through the opening and down the driveway. The round is won while it drives off.
    /// </summary>
    static IEnumerator Run(PlayerController p)
    {
        Running = true;
        Driver = p;
        Transform c = GetCar();
        GameManager gm = GameManager.Instance;
        if (c == null || gm == null) { Running = false; Driver = null; yield break; }

        // The player is in the car (invisible, no input); next round they come back in next to the garage.
        // The clown has not arrived yet (hiding phase only).
        Vector3 start0 = c.position;
        if (p == PlayerController.Instance)
        {
            p.BeginCarEscape(start0);
            if (CameraFollow.Instance != null) CameraFollow.Instance.FocusOn(c, 3.2f);
        }
        foreach (GameObject go in outlineParts) if (go) go.SetActive(false);

        // --- the door opens ---
        if (GarageDoor.Instance != null) yield return GarageDoor.Instance.Open();

        // --- engine start: lights on, exhaust, a shake ---
        var lights = new List<Light>();
        foreach (Transform t in c.GetComponentsInChildren<Transform>())
        {
            if (t.name == "Headlight") lights.Add(AddLight(t, LightType.Spot, new Color(1f, 0.92f, 0.75f), 4.5f, 16f, 50f));
            else if (t.name == "Taillight") lights.Add(AddLight(t, LightType.Point, new Color(1f, 0.1f, 0.05f), 1.2f, 2.5f, 0f));
        }
        Transform exhaust = null;
        foreach (Transform t in c.GetComponentsInChildren<Transform>()) if (t.name == "Exhaust") exhaust = t;
        ParticleSystem smoke = exhaust != null ? VisualUpgrade.MakeSmoke(exhaust) : null;
        AudioManager.PlayAt(AudioManager.Sfx.KillerHonk, c.position);

        Vector3 start = c.position;
        Quaternion startRot = c.rotation;
        for (float t = 0f; t < 0.9f; t += Time.deltaTime)
        {
            float amp = 0.025f * (1f - t / 0.9f) + 0.008f;
            c.position = start + new Vector3(0f, Mathf.Abs(Mathf.Sin(t * 55f)) * amp, 0f);
            c.rotation = startRot * Quaternion.Euler(Mathf.Sin(t * 47f) * 0.8f, 0f, 0f);
            yield return null;
        }
        c.position = start;
        c.rotation = startRot;

        // --- drive out: accelerate through the opening and down the driveway, wheels spinning ---
        var wheels = new List<Transform>();
        foreach (Transform t in c.GetComponentsInChildren<Transform>()) if (t.name == "Wheel") wheels.Add(t);
        Vector3 dir = c.right; // the car's front is local +X (it faces the gate)
        dir.y = 0f;
        dir.Normalize();
        const float total = 40f, accel = 6f, maxSpeed = 14f;
        float speed = 0f, dist = 0f, lastSmoke = 0f;
        bool won = false;
        while (dist < total)
        {
            float dt = Time.deltaTime;
            speed = Mathf.Min(maxSpeed, speed + accel * dt);
            dist += speed * dt;
            c.position = start + dir * dist;
            // Squat back under acceleration, settling as it reaches speed.
            float squat = (1f - speed / maxSpeed) * 2.2f;
            c.rotation = startRot * Quaternion.Euler(0f, 0f, squat);
            foreach (Transform w in wheels) w.RotateAround(w.position, -c.forward, speed * dt / 0.3f * Mathf.Rad2Deg);
            if (smoke != null && Time.time - lastSmoke > 0.05f)
            {
                lastSmoke = Time.time;
                smoke.Emit(speed < 6f ? 3 : 1);
            }
            // Once it is out in the driveway the round is won (the screen fades while it drives on).
            if (!won && dist > 12f)
            {
                won = true;
                Used = true;
                if (Net.IsServer) gm.CarDriverEscaped(p);
            }
            yield return null;
        }

        // The car is gone for good; the player comes back in on foot next round, next to the garage.
        Used = true;
        c.gameObject.SetActive(false);
        car = null;
        Running = false;
        Driver = null;
    }

    static Light AddLight(Transform at, LightType type, Color color, float intensity, float range, float angle)
    {
        var go = new GameObject("Light");
        go.transform.SetParent(at, false);
        go.transform.localPosition = new Vector3(0.6f, 0f, 0f);
        go.transform.rotation = Quaternion.LookRotation(at.parent.right * (type == LightType.Spot ? 1f : -1f) + Vector3.down * 0.15f);
        go.transform.localScale = Vector3.one;
        Light l = go.AddComponent<Light>();
        l.type = type;
        l.color = color;
        l.intensity = intensity;
        l.range = range;
        if (type == LightType.Spot) { l.spotAngle = angle; l.innerSpotAngle = angle * 0.5f; }
        l.shadows = LightShadows.None;
        return l;
    }
}
