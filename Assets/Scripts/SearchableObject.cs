using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A cabinet or dresser the player can search with E. Each one holds nothing, an energy drink (refills stamina)
/// or a card. It can be searched once per round (every cabinet refills at the start of the next round). During the hiding phase an unsearched one
/// has a blue outline. No colliders (never blocks the grid).
/// Network: the contents only exist on the host. A player asks the host to search; the host answers with what is inside.
/// </summary>
public class SearchableObject : MonoBehaviour
{
    public enum Contents { Nothing, EnergyDrink, Card }

    /// <summary>Every searchable object in the scene.</summary>
    public static readonly List<SearchableObject> All = new List<SearchableObject>();

    // Message shown by the HUD after a search.
    public static string ToastText = "";
    public static Color ToastColor = Color.white;
    public static float ToastUntil;

    public Contents contents = Contents.Nothing;
    public CardType card = CardType.Fortify;
    public float searchTime = 1.6f;
    public bool IsSearched { get; private set; }
    public Vector2Int Tile { get; private set; }

    bool dresser;
    Transform drawer, doorL, doorR;
    Light glow;
    OutlineShell outline;
    public static readonly Color HintColor = new Color(0.25f, 0.6f, 1f); // blue = can be searched
    Vector2Int cachedPlayerTile = new Vector2Int(-999, -999);
    bool cachedReach;

    void OnEnable() { All.Add(this); }
    void OnDisable() { All.Remove(this); }

    // ------------------------------------------------------------------ network

    /// <summary>The cabinet's number (spawn order, the same on every computer: the layout comes from a shared seed).</summary>
    public int Index { get; set; } = -1;

    public static SearchableObject ByIndex(int i)
    {
        foreach (SearchableObject o in All) if (o.Index == i) return o;
        return null;
    }

    /// <summary>Host: someone is searching it (nobody else can).</summary>
    public void MarkSearched()
    {
        IsSearched = true;
        cachedPlayerTile = new Vector2Int(-999, -999);
    }

    public static void WriteNet(MatchNet net)
    {
        var list = net.Cabinets;
        foreach (SearchableObject o in All)
        {
            if (o.Index < 0) continue;
            while (list.Count <= o.Index) list.Add(0);
            byte v = (byte)(o.IsSearched ? 1 : 0);
            if (list[o.Index] != v) list[o.Index] = v;
        }
    }

    public static void ReadNet(MatchNet net)
    {
        var list = net.Cabinets;
        foreach (SearchableObject o in All)
        {
            if (o.Index < 0 || o.Index >= list.Count) continue;
            bool searched = list[o.Index] != 0;
            if (searched == o.IsSearched) continue;
            o.IsSearched = searched;
            o.cachedPlayerTile = new Vector2Int(-999, -999);
            if (!searched) { o.openK = 0f; o.SetOpen(0f); } // refilled: closed again
        }
    }

    float openK;          // how far the doors / drawer are open (0..1)
    bool animatingSearch; // the local player's search animation drives the doors

    /// <summary>Builds the model and sets the tile. Called by the spawner. Forward (+Z) is the open front.</summary>
    public void Init(GridManager grid, Vector2Int tile, bool isDresser, Contents c, CardType cardType = CardType.Fortify)
    {
        card = cardType;
        Tile = tile;
        dresser = isDresser;
        contents = c;
        BuildModel();
    }

    public bool IsInReach(Vector2Int playerTile, GridManager grid)
    {
        if (playerTile == cachedPlayerTile) return cachedReach;
        cachedPlayerTile = playerTile;
        cachedReach = playerTile == Tile
                      || (GridManager.Manhattan(playerTile, Tile) == 1 && grid.CanStep(playerTile, Tile));
        return cachedReach;
    }

    void Start()
    {
        outline = new OutlineShell(transform, 0.05f);
    }

    void Update()
    {
        PlayerController p = PlayerController.Instance;
        GameManager gm = GameManager.Instance;
        GridManager grid = GridManager.Instance;
        // Only in the hiding phase, and only while it can still be searched.
        bool show = !IsSearched && gm != null && gm.InHidingPhase;
        bool near = show && p != null && grid != null && !p.IsBusy && !p.IsHidden && IsInReach(p.Tile, grid);
        if (outline != null) outline.Show(show, HintColor, near);
        // Someone else searched it: the doors swing open here too.
        if (IsSearched && !animatingSearch && openK < 1f)
        {
            openK = Mathf.Min(1f, openK + Time.deltaTime / 0.5f);
            SetOpen(Mathf.SmoothStep(0f, 1f, openK));
        }
        if (glow != null)
        {
            glow.enabled = near;
            if (near) glow.intensity = 0.8f + 0.35f * Mathf.Sin(Time.unscaledTime * 4f);
        }
    }

    /// <summary>Plays the opening animation, then gives the contents (decided by the host) to the player.</summary>
    public IEnumerator SearchRoutine(PlayerController player, Contents contents, CardType card)
    {
        IsSearched = true;
        if (glow) glow.enabled = false;
        AudioManager.Play(AudioManager.Sfx.Rustle);

        animatingSearch = true;
        float t = 0f;
        float open = searchTime * 0.35f;
        while (t < searchTime)
        {
            t += Time.deltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / open));
            SetOpen(k);
            openK = Mathf.Clamp01(t / open);
            yield return null;
        }
        animatingSearch = false;
        openK = 1f;

        if (contents == Contents.EnergyDrink)
        {
            player.RestoreStamina(player.maxStamina);
            AudioManager.Play(AudioManager.Sfx.Key);
            Toast("Found an energy drink - stamina restored", new Color(0.5f, 1f, 0.55f));
        }
        else if (contents == Contents.Card)
        {
            AudioManager.Play(AudioManager.Sfx.AllKeys);
            CardType? held = player.HeldCard;
            if (held.HasValue && held.Value != card)
            {
                // Already holding a different card: the player chooses which one to keep.
                bool tookNew = false;
                yield return player.ChooseCard(card, r => tookNew = r);
                if (tookNew)
                {
                    Toast($"Took card: {CardInfo.Name(card)} - {CardInfo.Description(card)}  (dropped {CardInfo.Name(held.Value)})", CardInfo.Tint(card), 4f);
                    if (IsEscapeItem(held.Value))
                    {
                        // The dropped car key / garage remote must not be lost: it stays in this cabinet.
                        player.LeaveItemInCabinet(this, held.Value);
                    }
                }
                else
                {
                    Toast($"Kept card: {CardInfo.Name(held.Value)}  (left {CardInfo.Name(card)} behind)", CardInfo.Tint(held.Value), 3f);
                    if (IsEscapeItem(card)) player.LeaveItemInCabinet(this, card); // the car key / garage remote stays in the cabinet, can be taken later
                }
            }
            else
            {
                player.AddCard(card);
                string extra = held.HasValue ? "  (you already had one)" : "";
                Toast($"Found card: {CardInfo.Name(card)} - {CardInfo.Description(card)}{extra}", CardInfo.Tint(card), 4f);
            }
        }
        else Toast("Nothing but dust.", new Color(0.85f, 0.82f, 0.75f));
    }

    /// <summary>
    /// New round: closes it and makes it searchable again with new contents. A Decoy, car key or garage remote
    /// nobody has found yet stays where it is.
    /// </summary>
    public void Refill(Contents c, CardType cardType)
    {
        if (KeepsSpecialItem) return;
        IsSearched = false;
        contents = c;
        card = cardType;
        cachedPlayerTile = new Vector2Int(-999, -999);
        openK = 0f;
        SetOpen(0f);
    }

    /// <summary>True if it still holds a Decoy, car key or garage remote nobody found yet (Refill leaves it alone).</summary>
    public bool KeepsSpecialItem => !IsSearched && contents == Contents.Card && (card == CardType.Decoy || IsEscapeItem(card));

    static bool IsEscapeItem(CardType t) { return t == CardType.CarKey || t == CardType.GarageRemote; }

    /// <summary>Host: the cabinet can be searched again (an escape item that was left behind is still inside).</summary>
    public void Reopen(CardType item)
    {
        IsSearched = false;
        contents = Contents.Card;
        card = item;
        openK = 0f;
        SetOpen(0f);
        cachedPlayerTile = new Vector2Int(-999, -999);
    }

    /// <summary>
    /// After a Decoy was placed no more Decoys can be found: every cabinet that still holds one
    /// gets another card instead.
    /// </summary>
    public static void RemoveDecoyCards() { RemoveCardsOfType(CardType.Decoy); }

    /// <summary>
    /// After a card of this type was used up (Decoy placed) no more of that type can be found:
    /// every cabinet that still holds one gets a different card instead.
    /// </summary>
    public static void RemoveCardsOfType(CardType type)
    {
        SearchableSpawner.UsedCards.Add(type);
        foreach (SearchableObject o in All)
            if (!o.IsSearched && o.contents == Contents.Card && o.card == type)
                o.card = SearchableSpawner.RandomCard();
    }

    static void Toast(string text, Color color, float seconds = 2.5f) { ShowToast(text, color, seconds); }

    /// <summary>Shows a short message above the prompt in the HUD.</summary>
    public static void ShowToast(string text, Color color, float seconds = 2.5f)
    {
        ToastText = text;
        ToastColor = color;
        ToastUntil = Time.time + seconds;
    }

    void SetOpen(float k)
    {
        if (drawer) drawer.localPosition = new Vector3(0f, 0.78f, 0.285f + 0.35f * k);
        if (doorL) doorL.localRotation = Quaternion.Euler(0f, -100f * k, 0f);
        if (doorR) doorR.localRotation = Quaternion.Euler(0f, 100f * k, 0f);
    }

    // ------------------------------------------------------------------ model

    static readonly System.Collections.Generic.Dictionary<string, Material> mats = new System.Collections.Generic.Dictionary<string, Material>();

    /// <summary>Shared material; named after a level material so VisualUpgrade gives it the same texture.</summary>
    static Material Mat(Color c, string name = null)
    {
        if (name != null && mats.TryGetValue(name, out Material cached) && cached != null) return cached;
        Shader s = Shader.Find("Universal Render Pipeline/Lit");
        if (s == null) s = Shader.Find("Standard");
        var m = new Material(s);
        m.color = c;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.15f);
        if (name != null) { m.name = name; mats[name] = m; }
        return m;
    }

    static Transform Box(string name, Transform parent, Vector3 pos, Vector3 scale, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = mat;
        Destroy(go.GetComponent<Collider>());
        return go.transform;
    }

    void BuildModel()
    {
        Material wood = Mat(new Color(0.2f, 0.125f, 0.08f), "HS_DarkWood");
        Material front = Mat(new Color(0.3f, 0.19f, 0.11f), "HS_Wood");
        Material metal = Mat(new Color(0.62f, 0.56f, 0.4f), "HS_Metal");

        if (dresser)
        {
            Box("Body", transform, new Vector3(0f, 0.45f, 0f), new Vector3(1.3f, 0.9f, 0.55f), wood);
            Box("DrawerLow", transform, new Vector3(0f, 0.22f, 0.285f), new Vector3(1.2f, 0.28f, 0.04f), front);
            Box("DrawerMid", transform, new Vector3(0f, 0.5f, 0.285f), new Vector3(1.2f, 0.26f, 0.04f), front);
            Box("HandleLow", transform, new Vector3(0f, 0.22f, 0.32f), new Vector3(0.25f, 0.04f, 0.03f), metal);
            Box("HandleMid", transform, new Vector3(0f, 0.5f, 0.32f), new Vector3(0.25f, 0.04f, 0.03f), metal);

            drawer = new GameObject("Drawer").transform; // top drawer slides out
            drawer.SetParent(transform, false);
            drawer.localPosition = new Vector3(0f, 0.78f, 0.285f);
            Box("Front", drawer, Vector3.zero, new Vector3(1.2f, 0.24f, 0.04f), front);
            Box("Handle", drawer, new Vector3(0f, 0f, 0.035f), new Vector3(0.25f, 0.04f, 0.03f), metal);
            Box("Inside", drawer, new Vector3(0f, -0.06f, -0.2f), new Vector3(1.1f, 0.1f, 0.4f), Mat(new Color(0.08f, 0.05f, 0.03f)));
        }
        else
        {
            Box("Body", transform, new Vector3(0f, 0.85f, 0f), new Vector3(1f, 1.7f, 0.55f), wood);
            doorL = new GameObject("DoorL").transform;
            doorL.SetParent(transform, false);
            doorL.localPosition = new Vector3(-0.47f, 0.85f, 0.285f);
            Box("Panel", doorL, new Vector3(0.235f, 0f, 0f), new Vector3(0.47f, 1.55f, 0.04f), front);
            Box("Knob", doorL, new Vector3(0.42f, 0f, 0.035f), new Vector3(0.04f, 0.12f, 0.03f), metal);
            doorR = new GameObject("DoorR").transform;
            doorR.SetParent(transform, false);
            doorR.localPosition = new Vector3(0.47f, 0.85f, 0.285f);
            Box("Panel", doorR, new Vector3(-0.235f, 0f, 0f), new Vector3(0.47f, 1.55f, 0.04f), front);
            Box("Knob", doorR, new Vector3(-0.42f, 0f, 0.035f), new Vector3(0.04f, 0.12f, 0.03f), metal);
        }

        // Warm glow shown while the player can search it.
        var lg = new GameObject("SearchGlow");
        lg.transform.SetParent(transform, false);
        lg.transform.localPosition = new Vector3(0f, 1.1f, 0.9f);
        glow = lg.AddComponent<Light>();
        glow.type = LightType.Point;
        glow.color = HintColor;
        glow.range = 3.2f;
        glow.intensity = 0.6f;
        glow.shadows = LightShadows.None;
        glow.enabled = false;

        VisualUpgrade.UpgradeAll(gameObject); // wood / metal textures like the rest of the house
    }
}
