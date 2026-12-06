using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A place where the player can hide (wardrobe, locker, barrel...).
/// The killer checks every spot once, in random order. Each spot owns one grid tile (its enter tile).
/// The player can hide from the enter tile, a tile next to it, or a tile right next to the object.
/// During the hiding phase every spot has a colored outline: green = free, red = already searched by the clown
/// (can not be used any more). It pulses brighter while the player is in reach.
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public class HidingSpot : MonoBehaviour
{
    public enum SpotType { Wardrobe, UnderBed, BehindCrate, Barrel, Locker, UnderTable, Curtain, Vent, UnderStairs }

    /// <summary>Every active hiding spot in the scene.</summary>
    public static readonly List<HidingSpot> All = new List<HidingSpot>();

    [Tooltip("What kind of hiding spot this is.")]
    public SpotType spotType;

    [Tooltip("Where the player stands to enter and where they come out.")]
    public Transform enterPoint;

    [Tooltip("Where the player is placed while hidden.")]
    public Transform hidePoint;

    [Tooltip("True while the player is inside.")]
    public bool isOccupied;

    [Header("Outline")]
    [Tooltip("Unlit material for the outline shell (created at runtime if empty).")]
    public Material outlineMaterial;
    public Color outlineColor = new Color(0.65f, 0.95f, 1f);
    [Tooltip("How much bigger the outline shell is than the object.")]
    public float outlineGrow = 0.09f;

    /// <summary>True once the killer has finished checking this spot (he never checks a spot twice).</summary>
    public bool IsChecked { get; private set; }

    /// <summary>The grid tile you stand on to use this spot.</summary>
    public Vector2Int Tile { get; private set; }

    /// <summary>True while a Decoy card sits at this spot (the player can not hide here then).</summary>
    public bool HasDecoy { get; private set; }
    GameObject decoyObject;

    /// <summary>Puts a small glowing decoy (a ticking music box) in front of this spot.</summary>
    public void PlaceDecoyMarker()
    {
        HasDecoy = true;
        if (decoyObject != null) return;
        Vector3 pos = (enterPoint != null ? enterPoint.position : transform.position);
        pos.y = 0.2f;
        decoyObject = new GameObject("Decoy");
        decoyObject.transform.position = pos;

        GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.transform.SetParent(decoyObject.transform, false);
        box.transform.localScale = new Vector3(0.4f, 0.3f, 0.3f);
        Destroy(box.GetComponent<Collider>());
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        var m = new Material(sh);
        m.color = new Color(0.75f, 0.95f, 0.45f);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", m.color);
        box.GetComponent<Renderer>().sharedMaterial = m;

        var lg = new GameObject("DecoyLight");
        lg.transform.SetParent(decoyObject.transform, false);
        lg.transform.localPosition = Vector3.up * 0.5f;
        Light l = lg.AddComponent<Light>();
        l.type = LightType.Point;
        l.color = new Color(0.75f, 0.95f, 0.45f);
        l.range = 4f;
        l.intensity = 1.2f;
        l.shadows = LightShadows.None;
    }

    /// <summary>Removes the decoy (the clown reached it).</summary>
    public void RemoveDecoy()
    {
        HasDecoy = false;
        if (decoyObject != null) Destroy(decoyObject);
        decoyObject = null;
    }

    public static readonly Color FreeColor = new Color(0.25f, 1f, 0.4f);
    public static readonly Color CheckedColor = new Color(1f, 0.18f, 0.12f);
    readonly List<Vector2Int> objectTiles = new List<Vector2Int>();
    OutlineShell outline;
    Vector3 barAnchor;
    Vector2Int cachedPlayerTile = new Vector2Int(-999, -999);
    bool cachedInReach;

    void OnEnable() { All.Add(this); indexDirty = true; }

    void OnDisable()
    {
        All.Remove(this);
        indexDirty = true;
        isOccupied = false;
        Occupant = null;
    }

    // ------------------------------------------------------------------ network

    // A fixed order (by position) that is the same on every computer, so a spot can be named by its index.
    static readonly List<HidingSpot> indexed = new List<HidingSpot>();
    static bool indexDirty = true;

    static void BuildIndex()
    {
        if (!indexDirty) return;
        indexDirty = false;
        indexed.Clear();
        indexed.AddRange(All);
        indexed.Sort((a, b) =>
        {
            Vector3 pa = a.transform.position, pb = b.transform.position;
            int c = Mathf.RoundToInt(pa.x * 100f).CompareTo(Mathf.RoundToInt(pb.x * 100f));
            return c != 0 ? c : Mathf.RoundToInt(pa.z * 100f).CompareTo(Mathf.RoundToInt(pb.z * 100f));
        });
    }

    /// <summary>The spot's number in the shared order.</summary>
    public int Index { get { BuildIndex(); return indexed.IndexOf(this); } }

    public static HidingSpot ByIndex(int i)
    {
        BuildIndex();
        return i >= 0 && i < indexed.Count ? indexed[i] : null;
    }

    /// <summary>Host: the player hiding here (null if empty).</summary>
    public PlayerController Occupant { get; private set; }

    /// <summary>Host: a player takes the spot.</summary>
    public void Occupy(PlayerController p)
    {
        Occupant = p;
        isOccupied = true;
    }

    /// <summary>Host: the player leaves the spot (only if he is the one in it).</summary>
    public void Release(PlayerController p)
    {
        if (Occupant != p) return;
        Occupant = null;
        isOccupied = false;
    }

    /// <summary>Host: everybody out (new round).</summary>
    public static void ReleaseAll()
    {
        foreach (HidingSpot s in All) { s.Occupant = null; s.isOccupied = false; }
    }

    /// <summary>Host: frees every spot this player holds (caught / left the game).</summary>
    public static void ReleaseAll(PlayerController p)
    {
        foreach (HidingSpot s in All) s.Release(p);
    }

    /// <summary>Host: copies checked / occupied / decoy of every spot into the shared list.</summary>
    public static void WriteNet(MatchNet net)
    {
        BuildIndex();
        var list = net.SpotFlags;
        while (list.Count < indexed.Count) list.Add(0);
        for (int i = 0; i < indexed.Count; i++)
        {
            HidingSpot s = indexed[i];
            byte f = (byte)((s.IsChecked ? 1 : 0) | (s.isOccupied ? 2 : 0) | (s.HasDecoy ? 4 : 0));
            if (list[i] != f) list[i] = f;
        }
    }

    /// <summary>Other players: takes the spots' state from the host.</summary>
    public static void ReadNet(MatchNet net)
    {
        BuildIndex();
        var list = net.SpotFlags;
        for (int i = 0; i < indexed.Count && i < list.Count; i++)
        {
            HidingSpot s = indexed[i];
            byte f = list[i];
            s.IsChecked = (f & 1) != 0;
            s.isOccupied = (f & 2) != 0;
            bool decoy = (f & 4) != 0;
            if (decoy && !s.HasDecoy) s.PlaceDecoyMarker();
            else if (!decoy && s.HasDecoy) s.RemoveDecoy();
        }
    }

    /// <summary>Host: a new match - nothing checked, nobody inside, no decoys.</summary>
    public static void ResetAll()
    {
        foreach (HidingSpot s in All) { s.IsChecked = false; s.Occupant = null; s.isOccupied = false; s.RemoveDecoy(); }
    }

    void Start()
    {
        GridManager grid = GridManager.Instance;
        if (grid == null || enterPoint == null) return;

        // Snap the enter point to the center of the nearest free walkable tile (one spot per tile).
        Tile = grid.ClaimNearest(enterPoint.position);
        enterPoint.position = grid.TileCenter(Tile) + Vector3.up;

        CollectObjectTiles(grid);
        outline = new OutlineShell(transform, outlineGrow);
        barAnchor = ComputeBarAnchor();
    }

    void Reset()
    {
        // The collider is only a detection zone, never a wall.
        GetComponent<BoxCollider>().isTrigger = true;
    }

    void Update()
    {
        if (outline == null) return;
        // Hints only in the hiding phase: green = free, red = searched. Nothing on the spot you are in or on a decoy.
        PlayerController player = PlayerController.Instance;
        GameManager gm = GameManager.Instance;
        GridManager grid = GridManager.Instance;
        bool show = gm != null && gm.InHidingPhase && !isOccupied && !HasDecoy;
        bool near = show && !IsChecked && player != null && grid != null && !player.IsBusy && !player.IsHidden
                    && IsInReach(player.Tile, grid);
        outline.Show(show, IsChecked ? CheckedColor : FreeColor, near);
    }

    /// <summary>Called by the killer when he finishes checking this spot.</summary>
    public void MarkChecked()
    {
        IsChecked = true;
    }

    /// <summary>Spots the player can still hide in (not searched yet).</summary>
    public static int CountUsable()
    {
        int n = 0;
        foreach (HidingSpot s in All) if (!s.IsChecked && s.enterPoint != null) n++;
        return n;
    }

    /// <summary>How many spots the killer has checked so far.</summary>
    public static int CountChecked()
    {
        int n = 0;
        foreach (HidingSpot s in All) if (s.IsChecked) n++;
        return n;
    }

    /// <summary>World point above the object where the killer's progress bar is drawn.</summary>
    public Vector3 BarAnchor => outline != null ? barAnchor : ComputeBarAnchor();

    Vector3 ComputeBarAnchor()
    {
        bool any = false;
        Bounds b = new Bounds(transform.position, Vector3.zero);
        foreach (Renderer r in GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r.gameObject.name == "Outline") continue; // the outline shell / hidden parts are not part of the look
            if (!any) { b = r.bounds; any = true; }
            else b.Encapsulate(r.bounds);
        }
        return new Vector3(b.center.x, b.max.y + 0.7f, b.center.z);
    }

    /// <summary>
    /// True if a player on this tile can hide here: on the enter tile, next to it (no wall between),
    /// or right next to one of the object's tiles (no wall between).
    /// </summary>
    public bool IsInReach(Vector2Int playerTile, GridManager grid)
    {
        if (playerTile == cachedPlayerTile) return cachedInReach;
        cachedPlayerTile = playerTile;
        cachedInReach = ComputeInReach(playerTile, grid);
        return cachedInReach;
    }

    bool ComputeInReach(Vector2Int playerTile, GridManager grid)
    {
        if (playerTile == Tile) return true;
        if (GridManager.Manhattan(playerTile, Tile) == 1 && grid.CanStep(playerTile, Tile)) return true;
        foreach (Vector2Int t in objectTiles)
            if (GridManager.Manhattan(playerTile, t) == 1 && !WallBetween(grid, playerTile, t)) return true;
        return false;
    }

    /// <summary>True if a wall (or another object) stands between two tile centers. This spot's own parts are ignored.</summary>
    bool WallBetween(GridManager grid, Vector2Int a, Vector2Int b)
    {
        Vector3 from = grid.TileCenter(a) + Vector3.up * 0.9f;
        Vector3 to = grid.TileCenter(b) + Vector3.up * 0.9f;
        foreach (RaycastHit hit in Physics.RaycastAll(from, to - from, Vector3.Distance(from, to), grid.blockingLayers, QueryTriggerInteraction.Ignore))
            if (!hit.transform.IsChildOf(transform) && GridManager.IsWall(hit.collider)) return true;
        return false;
    }

    void CollectObjectTiles(GridManager grid)
    {
        objectTiles.Clear();
        foreach (Collider col in GetComponentsInChildren<Collider>())
        {
            if (col.isTrigger) continue;
            Bounds b = col.bounds;
            Vector2Int min = grid.WorldToTile(b.min + new Vector3(0.05f, 0f, 0.05f));
            Vector2Int max = grid.WorldToTile(b.max - new Vector3(0.05f, 0f, 0.05f));
            for (int x = min.x; x <= max.x; x++)
                for (int y = min.y; y <= max.y; y++)
                {
                    var t = new Vector2Int(x, y);
                    if (!objectTiles.Contains(t)) objectTiles.Add(t);
                }
        }
    }
}
