using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

/// <summary>
/// Real-time player on the tile grid (one per connected player, spawned by the network).
/// Left click a tile: walk there along the shortest path (click again to change your mind).
/// Hold Space or Left Shift: run (uses stamina). E: hide in a nearby spot / search a cabinet.
///
/// Network: each player moves his own character (his position is sent by a NetworkTransform) and sends his
/// state (tile, hidden, card...) to the others. Everything shared goes through the host, who decides:
/// taking a hiding spot, searching a cabinet, the car, the cards that act on the clown, and being caught.
/// <see cref="Instance"/> is the local player; <see cref="All"/> lists every player.
/// </summary>
public class PlayerController : NetworkBehaviour
{
    /// <summary>The player sitting at this computer (null before the network starts).</summary>
    public static PlayerController Instance { get; private set; }
    /// <summary>Every player in the game.</summary>
    public static readonly List<PlayerController> All = new List<PlayerController>();

    public static PlayerController Find(ulong clientId)
    {
        foreach (PlayerController p in All) if (p != null && p.OwnerClientId == clientId) return p;
        return null;
    }

    public static readonly Color[] SlotColors =
    {
        new Color(1f, 0.82f, 0.25f), new Color(0.3f, 0.75f, 1f), new Color(1f, 0.35f, 0.75f), new Color(0.45f, 1f, 0.45f)
    };
    /// <summary>Where the players start (the old single player's spot).</summary>
    public static readonly Vector3 SpawnPoint = new Vector3(-25.5f, 0f, -1.5f);

    [Header("Movement (world units per second, one tile = 2 units)")]
    public float walkSpeed = 4.5f;
    public float runSpeed = 8f;
    [Tooltip("Degrees per second the body turns towards the walking direction.")]
    public float turnSpeed = 720f;
    [Tooltip("Height of the capsule's center above the floor.")]
    public float bodyHeight = 1f;
    [Tooltip("Distance walked per footstep sound.")]
    public float stride = 2.2f;

    [Header("Stamina (used for running)")]
    public float maxStamina = 100f;
    [Tooltip("Stamina lost per second while running (25 = 4 seconds from full).")]
    public float runDrain = 25f;
    [Tooltip("Stamina gained per second while standing still.")]
    public float regenRate = 12f;
    [Tooltip("Stamina gained per second while hidden.")]
    public float hiddenRegenRate = 30f;
    [Tooltip("After running out you can run again once stamina is back to this level.")]
    public float runRecover = 25f;

    [Header("Hiding")]
    public float hideMoveTime = 0.35f;
    [Tooltip("If on, once the player is hidden he can never leave the hiding spot.")]
    public bool lockInHidingSpot = true;
    /// <summary>True when the player is hidden and not allowed to leave.</summary>
    public bool IsLockedIn => IsHidden && lockInHidingSpot;

    // ------------------------------------------------------------------ network state

    // Written by the player himself.
    readonly NetworkVariable<int> netTile = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    readonly NetworkVariable<byte> netFlags = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    readonly NetworkVariable<short> netSpot = new NetworkVariable<short>(-1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    readonly NetworkVariable<byte> netCard = new NetworkVariable<byte>(NoCard, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    readonly NetworkVariable<Unity.Collections.FixedString64Bytes> netName = new NetworkVariable<Unity.Collections.FixedString64Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // Written by the host.
    readonly NetworkVariable<byte> netSlot = new NetworkVariable<byte>();
    readonly NetworkVariable<bool> netAlive = new NetworkVariable<bool>(true);
    readonly NetworkVariable<bool> netSafe = new NetworkVariable<bool>();

    const byte NoCard = 255;
    const byte FHidden = 1, FBusy = 2, FEntering = 4, FEscaping = 8, FVisible = 16, FInCar = 32;

    /// <summary>0..3, decides the color and the start tile.</summary>
    public int Slot => netSlot.Value;
    public Color SlotColor => SlotColors[Mathf.Clamp(Slot, 0, SlotColors.Length - 1)];
    /// <summary>The name the player typed on the main menu ("Player N" when empty).</summary>
    public string DisplayName
    {
        get
        {
            string n = netName.Value.ToString();
            return string.IsNullOrWhiteSpace(n) ? "Player " + (Slot + 1) : n;
        }
    }

    const string NameKey = "MS_PlayerName";
    public const int MaxNameLength = 16;

    static string savedName;

    /// <summary>
    /// The name typed on the main menu. Saved on this computer, but kept per running copy of the game,
    /// so two copies on one PC can use different names.
    /// </summary>
    public static string SavedName
    {
        get => savedName ??= PlayerPrefs.GetString(NameKey, "");
        set
        {
            string n = (value ?? "").Trim();
            if (n.Length > MaxNameLength) n = n.Substring(0, MaxNameLength);
            savedName = n;
            PlayerPrefs.SetString(NameKey, n);
            PlayerPrefs.Save();
        }
    }
    /// <summary>False once the clown caught him (online he watches the others from then on).</summary>
    public bool Alive => netAlive.Value;
    /// <summary>True when he got away this round (escape door / car): out of the house until the next round.</summary>
    public bool Safe => netSafe.Value;
    /// <summary>True while he sits in the car driving away.</summary>
    public bool InCar { get; private set; }
    /// <summary>Still in the house and alive: the clown can find him.</summary>
    public bool InHouse => Alive && !Safe && !InCar;
    /// <summary>The card as the host sees it (used for Fortify and Fight Back).</summary>
    public CardType? NetCard => netCard.Value == NoCard ? (CardType?)null : (CardType)netCard.Value;

    /// <summary>The tile the player stands on (the spot's tile while hidden).</summary>
    public Vector2Int Tile { get; private set; }
    public float Stamina { get; private set; }
    public bool IsRunning { get; private set; }
    /// <summary>Used by the body animation (leans forward while running).</summary>
    public bool IsDashMove => IsRunning;
    public bool IsHidden { get; private set; }
    /// <summary>True while the hide / leave animation plays (or the host has not answered a request yet).</summary>
    public bool IsBusy { get; private set; }
    public HidingSpot CurrentSpot { get; private set; }
    /// <summary>A free hiding spot on or next to the player's tile, or null.</summary>
    public HidingSpot AvailableSpot { get; private set; }
    /// <summary>A cabinet / dresser in reach that can be searched with E (only when no hiding spot is in reach), or null.</summary>
    public SearchableObject AvailableSearchable { get; private set; }
    /// <summary>True while the player runs to the escape exit by himself (no clicking).</summary>
    public bool IsEscaping => autoEscape;
    bool autoEscape;
    bool visibleSelf = true;

    // The player holds ONE card at a time: finding another one lets him choose which to keep.
    CardType? heldCard;
    public CardType? HeldCard => heldCard;
    /// <summary>The card the player holds (as a list of one, or empty).</summary>
    public IEnumerable<KeyValuePair<CardType, int>> Cards
    {
        get { if (heldCard.HasValue) yield return new KeyValuePair<CardType, int>(heldCard.Value, 1); }
    }
    public int CardCount(CardType t) => heldCard.HasValue && heldCard.Value == t ? 1 : 0;
    /// <summary>Takes a card. Returns the card that was replaced, or null if the hands were empty.</summary>
    public CardType? AddCard(CardType t)
    {
        CardType? old = heldCard;
        heldCard = t;
        return old;
    }
    // ---- Card choice: found a card while already holding another one ----
    public const float ChoiceIntro = 0.4f;    // seconds the cards need to fly in
    public const float ChoiceOutro = 0.3f;    // seconds of the pick animation
    /// <summary>True while the "keep yours or take the new one" screen is open.</summary>
    public bool CardChoiceActive { get; private set; }
    public CardType ChoiceHeld { get; private set; }
    public CardType ChoiceFound { get; private set; }
    /// <summary>Seconds since the choice opened (real time, drives the UI animation).</summary>
    public float ChoiceTime { get; private set; }
    /// <summary>-1 = still deciding, 0 = keep the card in hand, 1 = take the found card.</summary>
    public int ChoicePicked { get; private set; } = -1;
    /// <summary>Seconds since the pick (0..ChoiceOutro).</summary>
    public float ChoicePickTime { get; private set; }
    public bool ChoiceCanPick => CardChoiceActive && ChoicePicked < 0 && ChoiceTime >= ChoiceIntro;

    /// <summary>
    /// Shows both cards and waits for the player to decide (1 / Left / A = keep, 2 / Right / D = take the new one,
    /// or click a card). The game keeps running meanwhile. onDone(true) = the found card was taken.
    /// </summary>
    public IEnumerator ChooseCard(CardType found, System.Action<bool> onDone)
    {
        GameManager gm = GameManager.Instance;
        if (!heldCard.HasValue) { heldCard = found; onDone?.Invoke(true); yield break; }

        ChoiceHeld = heldCard.Value;
        ChoiceFound = found;
        ChoiceTime = 0f;
        ChoicePickTime = 0f;
        ChoicePicked = -1;
        CardChoiceActive = true;

        while (gm != null && gm.IsPlaying && ChoicePicked < 0)
        {
            ChoiceTime += Time.unscaledDeltaTime;
            Keyboard kb = Keyboard.current;
            if (kb != null && !gm.IsPaused)
            {
                if (kb.digit1Key.wasPressedThisFrame || kb.leftArrowKey.wasPressedThisFrame || kb.aKey.wasPressedThisFrame) PickCard(false);
                else if (kb.digit2Key.wasPressedThisFrame || kb.rightArrowKey.wasPressedThisFrame || kb.dKey.wasPressedThisFrame) PickCard(true);
            }
            yield return null;
        }

        // Pick animation (cards fly to the HUD / get thrown away).
        while (ChoicePicked >= 0 && ChoicePickTime < ChoiceOutro && gm != null && gm.IsPlaying)
        {
            ChoicePickTime += Time.unscaledDeltaTime;
            yield return null;
        }

        bool tookNew = ChoicePicked == 1;
        if (tookNew) heldCard = found;
        CardChoiceActive = false;
        ChoicePicked = -1;
        onDone?.Invoke(tookNew);
    }

    /// <summary>Called by the keys above and by the card buttons. takeNew = true takes the found card.</summary>
    public void PickCard(bool takeNew)
    {
        GameManager gm = GameManager.Instance;
        if (!ChoiceCanPick || gm == null || gm.IsPaused) return;
        ChoicePicked = takeNew ? 1 : 0;
        ChoicePickTime = 0f;
        AudioManager.Play(takeNew ? AudioManager.Sfx.AllKeys : AudioManager.Sfx.Key);
    }

    /// <summary>Uses up the held card if it is this type. Returns false otherwise.</summary>
    public bool TryUseCard(CardType t)
    {
        if (!heldCard.HasValue || heldCard.Value != t) return false;
        heldCard = null;
        return true;
    }

    GridManager grid;
    Camera cam;
    Renderer[] renderers;
    Light[] lights;
    NetworkTransform netTransform;
    Renderer ring;

    List<Vector2Int> path;
    int pathIndex;
    bool exhausted;
    float stepAccum;
    bool waitingForHost;      // a request (hide / search / decoy) was sent, the answer is not here yet
    Vector3? respawnNextRound; // where he comes back in after escaping / driving away

    Vector2Int previewGoal = new Vector2Int(-999, -999);
    Vector2Int previewFrom = new Vector2Int(-999, -999);
    List<Vector2Int> previewPath;

    void Awake()
    {
        BuildRing();
        renderers = GetComponentsInChildren<Renderer>();
        lights = GetComponentsInChildren<Light>();
        netTransform = GetComponent<NetworkTransform>();
        Stamina = maxStamina;
    }

    /// <summary>A colored ring on the floor under the player: tells the players apart.</summary>
    void BuildRing()
    {
        GameObject r = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        r.name = "SlotRing";
        r.transform.SetParent(transform, false);
        r.transform.localPosition = new Vector3(0f, 0.04f - bodyHeight, 0f);
        r.transform.localScale = new Vector3(1.1f, 0.01f, 1.1f);
        Destroy(r.GetComponent<Collider>());
        Shader s = Shader.Find("Universal Render Pipeline/Unlit");
        if (s == null) s = Shader.Find("Unlit/Color");
        var m = new Material(s);
        r.GetComponent<Renderer>().sharedMaterial = m;
        r.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ring = r.GetComponent<Renderer>();
    }

    public override void OnNetworkSpawn()
    {
        All.Add(this);
        grid = GridManager.Instance;
        cam = Camera.main;
        if (IsServer) netSlot.Value = (byte)FreeSlot();
        if (IsOwner)
        {
            Instance = this;
            if (grid != null) Warp(SpawnTile());
        }
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        if (Instance == this) Instance = null;
        // A player who left while hiding frees his spot; the rules check whether the match is over.
        if (Net.Active && Net.NM.IsServer && GameManager.Instance != null) GameManager.Instance.OnPlayerLeft(this);
    }

    int FreeSlot()
    {
        for (int s = 0; s < SlotColors.Length; s++)
        {
            bool used = false;
            foreach (PlayerController p in All) if (p != this && p.netSlot.Value == s) used = true;
            if (!used) return s;
        }
        return 0;
    }

    /// <summary>The start tile of this player: the old start tile, the next players on the tiles around it.</summary>
    Vector2Int SpawnTile()
    {
        Vector2Int start = grid.NearestWalkable(grid.WorldToTile(SpawnPoint));
        var order = new List<Vector2Int> { start };
        var seen = new HashSet<Vector2Int> { start };
        for (int i = 0; i < order.Count && order.Count <= Slot; i++)
            foreach (Vector2Int d in new[] { Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down })
            {
                Vector2Int n = order[i] + d;
                if (seen.Add(n) && grid.CanStep(order[i], n)) order.Add(n);
            }
        return order[Mathf.Min(Slot, order.Count - 1)];
    }

    Vector3 TilePosition(Vector2Int t) => grid.TileCenter(t) + Vector3.up * bodyHeight;

    /// <summary>Jumps to a tile (the other players do not see it slide there).</summary>
    void Warp(Vector2Int t)
    {
        Tile = t;
        Vector3 p = TilePosition(t);
        if (netTransform != null && IsSpawned && netTransform.CanCommitToTransform) netTransform.Teleport(p, transform.rotation, transform.localScale);
        else transform.position = p;
    }

    // ------------------------------------------------------------------ frame

    void Update()
    {
        if (!IsSpawned) return;
        if (grid == null) grid = GridManager.Instance;
        if (grid == null) return;
        if (IsOwner) OwnerUpdate();
        else ReadState();
        ApplyLook();
    }

    /// <summary>The other players' state, as their owners sent it.</summary>
    void ReadState()
    {
        int t = netTile.Value;
        Tile = new Vector2Int((t >> 12) - 2048, (t & 0xFFF) - 2048);
        byte f = netFlags.Value;
        IsHidden = (f & FHidden) != 0;
        IsBusy = (f & FBusy) != 0;
        IsEnteringSpot = (f & FEntering) != 0;
        autoEscape = (f & FEscaping) != 0;
        visibleSelf = (f & FVisible) != 0;
        InCar = (f & FInCar) != 0;
        CurrentSpot = HidingSpot.ByIndex(netSpot.Value);
    }

    void WriteState()
    {
        int t = ((Tile.x + 2048) << 12) | ((Tile.y + 2048) & 0xFFF);
        if (netTile.Value != t) netTile.Value = t;
        byte f = 0;
        if (IsHidden) f |= FHidden;
        if (IsBusy) f |= FBusy;
        if (IsEnteringSpot) f |= FEntering;
        if (autoEscape) f |= FEscaping;
        if (visibleSelf) f |= FVisible;
        if (InCar) f |= FInCar;
        if (netFlags.Value != f) netFlags.Value = f;
        short spot = (short)(CurrentSpot != null ? CurrentSpot.Index : -1);
        if (netSpot.Value != spot) netSpot.Value = spot;
        byte card = heldCard.HasValue ? (byte)heldCard.Value : NoCard;
        if (netCard.Value != card) netCard.Value = card;
        string name = SavedName;
        if (netName.Value.ToString() != name) netName.Value = new Unity.Collections.FixedString64Bytes(name);
    }

    /// <summary>Shows the model only while it is in the house, playing, and not hidden / caught / gone.</summary>
    void ApplyLook()
    {
        GameManager gm = GameManager.Instance;
        bool show = visibleSelf && Alive && !Safe && gm != null && gm.State != GameManager.GameState.Menu;
        foreach (Renderer r in renderers) if (r) r.enabled = show;
        foreach (Light l in lights) if (l) l.enabled = show;
        if (ring != null)
        {
            Color c = SlotColor;
            c.a = 1f;
            if (ring.sharedMaterial.color != c)
            {
                ring.sharedMaterial.color = c;
                if (ring.sharedMaterial.HasProperty("_BaseColor")) ring.sharedMaterial.SetColor("_BaseColor", c);
            }
        }
    }

    void OwnerUpdate()
    {
        GameManager gm = GameManager.Instance;
        if (IsHidden || !Alive) { AvailableSpot = null; BlockedSpot = null; }
        else AvailableSpot = FindSpot();
        AvailableSearchable = (IsHidden || !Alive || AvailableSpot != null) ? null : FindSearchable();
        CarEscape.UpdateHighlight(this); // yellow glow on the car when you bring the key / remote

        OwnerActions(gm);
        WriteState();
    }

    void OwnerActions(GameManager gm)
    {
        bool canAct = gm != null && gm.CanPlayerAct && !IsBusy && Alive && !Safe && !InCar;
        if (!canAct)
        {
            if (gm != null && gm.IsPlaying) grid.ClearHighlights();
            IsRunning = false;
            return;
        }

        // Flashbang run: he runs to another hiding spot by himself, input is ignored.
        if (flashState != 0)
        {
            grid.ClearHighlights();
            if (flashState == 2) UpdateFlashRun();
            else IsRunning = false;
            return;
        }

        // Escape run: follow the path to the exit on his own (runs while stamina lasts). No other input.
        if (autoEscape)
        {
            grid.ClearHighlights();
            Move(true);
            if (path == null) ReachedEscapeDoor();
            return;
        }

        Keyboard kb = Keyboard.current;
        if (kb != null && kb.eKey.wasPressedThisFrame)
        {
            HideOrExit();
            return;
        }
        if (kb != null && kb.qKey.wasPressedThisFrame)
        {
            UseEscapeCard();
            return;
        }
        if (kb != null && kb.gKey.wasPressedThisFrame)
        {
            if (CanFlash) UseFlashbang();
            return;
        }
        if (kb != null && kb.fKey.wasPressedThisFrame)
        {
            if (IsHidden) TriggerDecoy();
            else PlaceDecoy();
            return;
        }

        if (IsHidden)
        {
            grid.ClearHighlights();
            IsRunning = false;
            Stamina = Mathf.Min(maxStamina, Stamina + hiddenRegenRate * Time.deltaTime);
            return;
        }

        bool runKey = kb != null && (kb.spaceKey.isPressed || kb.leftShiftKey.isPressed);
        UpdateMouse();
        Move(runKey);
    }

    // ------------------------------------------------------------------ mouse + walking

    void UpdateMouse()
    {
        Mouse mouse = Mouse.current;
        if (cam == null) cam = Camera.main; // the scene (and its camera) is reloaded on "play again"
        if (mouse == null || cam == null) return;

        // Clicks on buttons must not move the player.
        bool overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        Vector2Int? hovered = null;
        if (!overUI)
        {
            Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float dist))
            {
                Vector2Int t = grid.WorldToTile(ray.GetPoint(dist));
                if (grid.IsWalkable(t)) hovered = t;
            }
        }
        grid.ShowHover(hovered);

        // While walking show the rest of the path; otherwise the path to the tile under the mouse.
        if (path != null)
        {
            grid.ShowPath(path.GetRange(pathIndex, path.Count - pathIndex));
        }
        else if (hovered.HasValue && hovered.Value != Tile)
        {
            if (previewGoal != hovered.Value || previewFrom != Tile)
            {
                previewGoal = hovered.Value;
                previewFrom = Tile;
                previewPath = grid.FindPath(Tile, hovered.Value);
            }
            grid.ShowPath(previewPath);
        }
        else grid.ShowPath(null);

        if (hovered.HasValue && hovered.Value != Tile && mouse.leftButton.wasPressedThisFrame)
            StartWalk(hovered.Value);
    }

    void StartWalk(Vector2Int goal)
    {
        List<Vector2Int> p = grid.FindPath(Tile, goal);
        if (p == null || p.Count == 0) return;
        path = p;
        pathIndex = 0;
    }

    void Move(bool runKey, bool free = false)
    {
        float dt = Time.deltaTime;
        bool walking = path != null && pathIndex < path.Count;
        IsRunning = false;

        if (!walking)
        {
            path = null;
            Regen(regenRate * dt);
            return;
        }

        bool run = free || (runKey && !exhausted && Stamina > 0f);
        float speed = walkSpeed;
        if (run)
        {
            speed = runSpeed;
            IsRunning = true;
            if (!free)
            {
                Stamina = Mathf.Max(0f, Stamina - runDrain * dt);
                if (Stamina <= 0f) exhausted = true;
            }
        }
        else Regen(regenRate * 0.5f * dt); // slow recovery while walking

        Vector3 pos = transform.position;
        Vector3 target = TilePosition(path[pathIndex]);
        Vector3 next = Vector3.MoveTowards(pos, target, speed * dt);

        Vector3 dir = target - pos;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(dir), turnSpeed * dt);
        transform.position = next;
        Tile = grid.WorldToTile(next);

        stepAccum += Vector3.Distance(pos, next);
        float strideNow = run ? stride * 1.3f : stride;
        if (stepAccum >= strideNow)
        {
            stepAccum = 0f;
            AudioManager.Play(AudioManager.Sfx.Footstep);
        }

        if ((next - target).sqrMagnitude < 0.0004f)
        {
            pathIndex++;
            if (pathIndex >= path.Count) path = null;
        }
    }

    void Regen(float amount)
    {
        Stamina = Mathf.Min(maxStamina, Stamina + amount);
        if (exhausted && Stamina >= runRecover) exhausted = false;
    }

    // ------------------------------------------------------------------ hiding (E key / HIDE button)

    /// <summary>Hides in the nearby spot, searches a cabinet, or loads the car.</summary>
    public void HideOrExit()
    {
        GameManager gm = GameManager.Instance;
        if (!IsOwner || gm == null || !gm.CanPlayerAct || IsBusy || flashState != 0 || !Alive || Safe || InCar) return;

        // Escape card active and standing at the opened exit: E gets you out.
        if (autoEscape && gm.EscapeDoor != null && gm.EscapeDoor.PlayerNear)
        {
            ReachedEscapeDoor();
            return;
        }
        if (autoEscape) return; // already running for the exit

        if (IsHidden)
        {
            if (!lockInHidingSpot) StartCoroutine(ExitAction());
        }
        else if (CarEscape.CanDeliver(this)) DeliverToCar();
        else if (AvailableSpot != null) RequestEnter(AvailableSpot);
        else if (AvailableSearchable != null) RequestSearch(AvailableSearchable);
        else if (BlockedSpot != null)
            SearchableObject.ShowToast("The clown already searched here - you can't hide in it.", new Color(1f, 0.4f, 0.35f), 2.5f);
    }

    /// <summary>A spot in reach that can not be used because the clown already searched it (shown red).</summary>
    public HidingSpot BlockedSpot { get; private set; }

    /// <summary>True while the hide animation plays (the spot is already taken, the player is not hidden yet).</summary>
    public bool IsEnteringSpot { get; private set; }

    /// <summary>Asks the host for the spot (two players can not take the same one).</summary>
    void RequestEnter(HidingSpot spot)
    {
        if (waitingForHost || spot == null) return;
        waitingForHost = true;
        IsBusy = true;
        IsRunning = false;
        path = null;
        grid.ClearHighlights();
        EnterSpotRpc((short)spot.Index, Tile.x, Tile.y);
    }

    [Rpc(SendTo.Server)]
    void EnterSpotRpc(short spotIndex, int fromX, int fromY)
    {
        HidingSpot spot = HidingSpot.ByIndex(spotIndex);
        GameManager gm = GameManager.Instance;
        KillerAI killer = KillerAI.Instance;
        bool ok = spot != null && gm != null && gm.IsPlaying && !spot.isOccupied && !spot.IsChecked && !spot.HasDecoy
                  && InHouse && (killer == null || killer.CheckingSpot != spot);
        if (ok)
        {
            spot.Occupy(this);
            // The killer (if he is already hunting) decides whether he saw this player go in.
            if (killer != null) killer.NotifyPlayerHid(spot, new Vector2Int(fromX, fromY), this);
        }
        EnterAnswerRpc(spotIndex, ok);
    }

    [Rpc(SendTo.Owner)]
    void EnterAnswerRpc(short spotIndex, bool ok)
    {
        waitingForHost = false;
        HidingSpot spot = HidingSpot.ByIndex(spotIndex);
        if (ok && spot != null && Alive) StartCoroutine(EnterAction(spot));
        else
        {
            IsBusy = false;
            if (Alive) SearchableObject.ShowToast("Someone else got there first.", new Color(1f, 0.6f, 0.35f), 2f);
        }
    }

    [Rpc(SendTo.Server)]
    void LeaveSpotRpc(short spotIndex)
    {
        HidingSpot spot = HidingSpot.ByIndex(spotIndex);
        if (spot != null) spot.Release(this);
    }

    // ------------------------------------------------------------------ rounds

    /// <summary>The match starts: back to the start tile, empty hands.</summary>
    public void OnMatchStart()
    {
        heldCard = null;
        placedDecoy = null;
        decoyTriggered = false;
        respawnNextRound = null;
        ResetForRound();
        Warp(SpawnTile());
    }

    /// <summary>
    /// A new round starts: the player comes out of his hiding spot, on a tile next to it,
    /// or where he got away (escape door / car). Cards are kept.
    /// </summary>
    public void ResetForRound()
    {
        StopAllCoroutines();
        if (grid == null) grid = GridManager.Instance;
        Vector2Int t = Tile;
        if (CurrentSpot != null) t = CurrentSpot.Tile;
        CurrentSpot = null;
        if (respawnNextRound.HasValue) t = grid.NearestWalkable(grid.WorldToTile(respawnNextRound.Value));
        respawnNextRound = null;
        Warp(t);
        IsHidden = false;
        IsBusy = false;
        IsEnteringSpot = false;
        IsRunning = false;
        InCar = false;
        autoEscape = false;
        waitingForHost = false;
        flashState = 0;
        flashTarget = null;
        CardChoiceActive = false;
        ChoicePicked = -1;
        path = null;
        Stamina = maxStamina;
        exhausted = false;
        SetVisible(true);
        if (grid != null) grid.ClearHighlights();
    }

    // ------------------------------------------------------------------ host: alive / safe

    /// <summary>Host: caught by the clown.</summary>
    public void ServerSetCaught()
    {
        if (!IsServer) return;
        netAlive.Value = false;
        if (CurrentSpot != null) CurrentSpot.Release(this);
        foreach (HidingSpot s in HidingSpot.All) s.Release(this);
    }

    /// <summary>Host: start of a match (everybody alive) / start of a round (nobody safe).</summary>
    public void ServerResetMatch() { if (IsServer) { netAlive.Value = true; netSafe.Value = false; } }
    public void ServerSetSafe(bool safe) { if (IsServer) netSafe.Value = safe; }

    /// <summary>Host: the clown used one of this player's cards (Fortify, Fight Back).</summary>
    [Rpc(SendTo.Owner)]
    public void ConsumeCardRpc(byte card)
    {
        if (heldCard.HasValue && (byte)heldCard.Value == card) heldCard = null;
    }

    // ------------------------------------------------------------------ Escape card

    /// <summary>
    /// Q: uses the Escape card. The player leaves his hiding spot (even though it is locked) and runs to the
    /// open exit by himself, while the clown rushes him.
    /// </summary>
    public void UseEscapeCard()
    {
        GameManager gm = GameManager.Instance;
        if (!IsOwner || gm == null || !gm.CanPlayerAct || IsBusy || flashState != 0 || autoEscape || gm.EscapeActive || gm.IsRevealing) return;
        if (CardCount(CardType.Escape) <= 0) { EscapeHint("You need an Escape card to escape."); return; }
        if (!gm.EscapeArmed || gm.EscapeDoor == null) { EscapeHint("The escape door opens when the clown starts searching."); return; }
        if (IsHidden && !TryGetExitTile(CurrentSpot, out Vector2Int _)) { EscapeHint("The clown blocks your way out!"); return; }

        Debug.Log("[Escape] Q pressed: using the Escape card.");
        StartCoroutine(EscapeRun(gm));
    }

    static void EscapeHint(string message)
    {
        Debug.Log("[Escape] " + message);
        SearchableObject.ShowToast(message, new Color(1f, 0.8f, 0.4f), 2.5f);
    }

    IEnumerator EscapeRun(GameManager gm)
    {
        if (IsHidden) yield return StartCoroutine(ExitAction());

        // Go to the reachable tile that is closest to the open exit.
        Vector3 door = gm.EscapeDoor.transform.position;
        Dictionary<Vector2Int, Vector2Int> reach = grid.Reachable(Tile, int.MaxValue);
        Vector2Int goal = Tile;
        float best = float.MaxValue;
        foreach (KeyValuePair<Vector2Int, Vector2Int> kv in reach)
        {
            Vector3 c = grid.TileCenter(kv.Key);
            float d = (c.x - door.x) * (c.x - door.x) + (c.z - door.z) * (c.z - door.z);
            if (d < best)
            {
                best = d;
                goal = kv.Key;
            }
        }

        List<Vector2Int> p = grid.FindPath(Tile, goal);
        if (p == null || p.Count == 0)
        {
            // Should not happen; the card is kept and the clown is not alerted.
            SearchableObject.ShowToast("No way to the exit!", Color.red, 3f);
            yield break;
        }
        TryUseCard(CardType.Escape);
        path = p;
        pathIndex = 0;
        autoEscape = true;
        EscapeStartedRpc(); // only now: the clown rushes the player
    }

    [Rpc(SendTo.Server)]
    void EscapeStartedRpc()
    {
        if (GameManager.Instance != null) GameManager.Instance.ActivateEscape(this);
    }

    /// <summary>At the open door: out of the house for this round.</summary>
    void ReachedEscapeDoor()
    {
        autoEscape = false;
        GameManager gm = GameManager.Instance;
        respawnNextRound = gm != null && gm.EscapeDoor != null ? gm.EscapeDoor.transform.position : transform.position;
        SetVisible(false);
        EscapedRpc();
    }

    [Rpc(SendTo.Server)]
    void EscapedRpc()
    {
        if (GameManager.Instance != null) GameManager.Instance.EscapeSucceeded(this);
    }

    // ------------------------------------------------------------------ Car escape items (car key / garage remote)

    /// <summary>The CAR KEY / GARAGE REMOTE are normal cards: they take the card slot until they are left in the car.</summary>
    public bool HasCarKey => heldCard.HasValue && heldCard.Value == CardType.CarKey;
    public bool HasGarageRemote => heldCard.HasValue && heldCard.Value == CardType.GarageRemote;

    /// <summary>Hands the card over (left in the car). Returns false if the player did not hold it.</summary>
    public bool TakeItem(CardType t) { return TryUseCard(t); }

    void DeliverToCar()
    {
        CardType item = HasCarKey ? CardType.CarKey : CardType.GarageRemote;
        if (!TakeItem(item)) return;
        AudioManager.Play(AudioManager.Sfx.Key);
        DeliverRpc((byte)item);
    }

    [Rpc(SendTo.Server)]
    void DeliverRpc(byte item)
    {
        CarEscape.ServerDeliver(this, (CardType)item);
    }

    /// <summary>The getaway starts: the player sits in the car (invisible, no input). Next round he comes back next to the garage.</summary>
    public void BeginCarEscape(Vector3 comeBackAt)
    {
        if (!IsOwner) return;
        IsBusy = true;
        IsRunning = false;
        InCar = true;
        path = null;
        respawnNextRound = comeBackAt;
        if (grid != null) grid.ClearHighlights();
        SetVisible(false);
    }

    // ------------------------------------------------------------------ Flashbang card

    public const float FlashSeconds = 4f;      // how long the clown is blinded
    public const float FlashRangeTiles = 6f;   // "close" = within this many tiles (or he is checking your spot)
    const int FlashPoolSize = 4;               // he runs to one of this many nearest (unchecked) hiding spots, at random
    const int FlashMinKillerTiles = 3;         // the new spot must be at least this far from the clown

    /// <summary>Time.time of the last flash (the HUD fades a white flash from it).</summary>
    public static float LastFlashTime = -999f;

    int flashState;            // 0 = no, 1 = leaving the spot, 2 = running to the new spot
    HidingSpot flashTarget;

    /// <summary>True when G would throw the flashbang: hidden, holding the card, clown at your spot or close.</summary>
    public bool CanFlash
    {
        get
        {
            KillerAI k = KillerAI.Instance;
            if (!IsHidden || IsBusy || flashState != 0 || autoEscape || CardCount(CardType.Flashbang) <= 0) return false;
            if (k == null || !k.IsHunting || k.EscapeMode || k.IsStunned || grid == null) return false;
            if (k.CheckingSpot != null && k.CheckingSpot == CurrentSpot) return true;
            return k.DistanceTo(this) <= FlashRangeTiles * grid.tileSize;
        }
    }

    public void UseFlashbang()
    {
        GameManager gm = GameManager.Instance;
        if (!IsOwner || gm == null || !gm.CanPlayerAct || !CanFlash) return;
        StartCoroutine(FlashbangRoutine());
    }

    IEnumerator FlashbangRoutine()
    {
        Color tint = CardInfo.Tint(CardType.Flashbang);
        KillerAI killer = KillerAI.Instance;
        HidingSpot from = CurrentSpot;
        if (!TryGetExitTile(from, out Vector2Int exitTile))
        {
            SearchableObject.ShowToast("The clown blocks your way out!", tint, 2.5f);
            yield break;
        }
        HidingSpot dest = FindFlashDestination(exitTile, from, killer);
        if (dest == null)
        {
            SearchableObject.ShowToast("No free hiding spot nearby to run to.", tint, 2.5f);
            yield break; // the card is not used up
        }

        TryUseCard(CardType.Flashbang);
        flashState = 1;
        LastFlashTime = Time.time;
        FlashRpc((short)from.Index); // blinds the clown; the spot you leave counts as searched
        AudioManager.Play(AudioManager.Sfx.DangerSting);
        SearchableObject.ShowToast("FLASH! The clown is blinded - run!", tint, 3f);

        yield return StartCoroutine(ExitAction());

        List<Vector2Int> p = grid.FindPath(Tile, dest.Tile);
        if (p == null || dest.isOccupied)
        {
            flashState = 0; // no way: stay in the open, the clown is still blind
            yield break;
        }
        path = p;
        pathIndex = 0;
        flashTarget = dest;
        flashState = 2;
    }

    [Rpc(SendTo.Server)]
    void FlashRpc(short fromSpot)
    {
        KillerAI killer = KillerAI.Instance;
        if (killer != null) killer.Flash(FlashSeconds);
        HidingSpot spot = HidingSpot.ByIndex(fromSpot);
        if (spot != null) spot.MarkChecked(); // the clown never comes back to it
    }

    /// <summary>
    /// One of the 4 nearest free hiding spots (by walking distance), picked at random.
    /// Spots the clown already checked are never used, nor the one he is checking now or ones right next to him.
    /// </summary>
    HidingSpot FindFlashDestination(Vector2Int fromTile, HidingSpot from, KillerAI killer)
    {
        var options = new List<KeyValuePair<HidingSpot, int>>();
        Vector2Int kt = killer.Tile;
        foreach (HidingSpot s in HidingSpot.All)
        {
            if (s == from || s.isOccupied || s.enterPoint == null || s.IsChecked || s.HasDecoy || s == killer.CheckingSpot) continue;
            if (GridManager.Chebyshev(kt, s.Tile) < FlashMinKillerTiles) continue;
            List<Vector2Int> p = grid.FindPath(fromTile, s.Tile);
            if (p == null) continue;
            options.Add(new KeyValuePair<HidingSpot, int>(s, p.Count));
        }
        if (options.Count == 0) return null;
        options.Sort((x, y) => x.Value.CompareTo(y.Value));
        int pool = Mathf.Min(FlashPoolSize, options.Count);
        return options[Random.Range(0, pool)].Key;
    }

    void UpdateFlashRun()
    {
        Move(true, true); // free sprint
        if (path != null) return;
        HidingSpot d = flashTarget;
        flashTarget = null;
        flashState = 0;
        if (d != null && !d.isOccupied && !d.IsChecked && !IsHidden) RequestEnter(d);
    }

    // ------------------------------------------------------------------ Decoy card

    HidingSpot placedDecoy;
    bool decoyTriggered;

    /// <summary>True while a placed decoy is waiting: from a hiding spot, F sends the clown to it.</summary>
    public bool CanTriggerDecoy => placedDecoy != null && placedDecoy.HasDecoy && !decoyTriggered;

    /// <summary>
    /// F next to a hiding spot (not hidden): puts the Decoy card there. The card is used up, but nothing happens yet:
    /// hide somewhere, then press F again to make the clown go to the decoy.
    /// </summary>
    public void PlaceDecoy()
    {
        GameManager gm = GameManager.Instance;
        if (!IsOwner || gm == null || !gm.CanPlayerAct || IsBusy || flashState != 0 || IsHidden || autoEscape || CardCount(CardType.Decoy) <= 0) return;
        if (AvailableSpot == null)
        {
            string msg = BlockedSpot != null ? "The clown already searched that spot - pick an unchecked one." : "Go next to a hiding spot to place the decoy.";
            SearchableObject.ShowToast(msg, new Color(0.75f, 0.95f, 0.45f), 2.5f);
            return;
        }
        if (CanTriggerDecoy)
        {
            SearchableObject.ShowToast("Your other decoy is still waiting.", new Color(0.75f, 0.95f, 0.45f), 2.5f);
            return;
        }
        if (waitingForHost) return;
        waitingForHost = true;
        PlaceDecoyRpc((short)AvailableSpot.Index);
    }

    [Rpc(SendTo.Server)]
    void PlaceDecoyRpc(short spotIndex)
    {
        HidingSpot spot = HidingSpot.ByIndex(spotIndex);
        bool ok = spot != null && !spot.isOccupied && !spot.IsChecked && !spot.HasDecoy;
        if (ok)
        {
            spot.PlaceDecoyMarker();
            SearchableObject.RemoveDecoyCards(); // no more decoys to find in the cabinets
        }
        DecoyAnswerRpc(spotIndex, ok);
    }

    [Rpc(SendTo.Owner)]
    void DecoyAnswerRpc(short spotIndex, bool ok)
    {
        waitingForHost = false;
        if (!ok)
        {
            SearchableObject.ShowToast("You can't put the decoy there.", new Color(0.75f, 0.95f, 0.45f), 2.5f);
            return;
        }
        TryUseCard(CardType.Decoy); // used up when placed
        placedDecoy = HidingSpot.ByIndex(spotIndex);
        decoyTriggered = false;
        AudioManager.Play(AudioManager.Sfx.Rustle);
        SearchableObject.ShowToast("Decoy placed. Hide, then press F to send the clown to it.", new Color(0.75f, 0.95f, 0.45f), 4f);
    }

    /// <summary>F while hidden: the clown goes straight to the decoy, then carries on searching normally. Returns true if it did.</summary>
    public bool TriggerDecoy()
    {
        GameManager gm = GameManager.Instance;
        if (!IsOwner || gm == null || !gm.CanPlayerAct || IsBusy || !IsHidden || autoEscape || gm.EscapeActive) return false;
        if (placedDecoy == null || decoyTriggered) return false; // nothing to trigger
        if (!placedDecoy.HasDecoy || placedDecoy.IsChecked)
        {
            SearchableObject.ShowToast("The clown already searched there - the decoy does nothing.", new Color(0.75f, 0.95f, 0.45f), 2.5f);
            return false;
        }
        decoyTriggered = true;
        TriggerDecoyRpc((short)placedDecoy.Index);
        AudioManager.Play(AudioManager.Sfx.Rustle);
        SearchableObject.ShowToast("Decoy triggered! The clown is heading there.", new Color(0.75f, 0.95f, 0.45f), 3.5f);
        return true;
    }

    [Rpc(SendTo.Server)]
    void TriggerDecoyRpc(short spotIndex)
    {
        HidingSpot spot = HidingSpot.ByIndex(spotIndex);
        if (spot != null && KillerAI.Instance != null) KillerAI.Instance.LureTo(spot);
    }

    // ------------------------------------------------------------------ searching cabinets

    /// <summary>Asks the host to open the cabinet (two players can not search the same one).</summary>
    void RequestSearch(SearchableObject obj)
    {
        if (waitingForHost) return;
        waitingForHost = true;
        IsBusy = true;
        IsRunning = false;
        path = null;
        grid.ClearHighlights();
        SearchRpc((short)obj.Index);
    }

    [Rpc(SendTo.Server)]
    void SearchRpc(short index)
    {
        SearchableObject obj = SearchableObject.ByIndex(index);
        bool ok = obj != null && !obj.IsSearched && InHouse;
        if (ok) obj.MarkSearched();
        SearchAnswerRpc(index, ok, ok ? (byte)obj.contents : (byte)0, ok ? (byte)obj.card : (byte)0);
    }

    [Rpc(SendTo.Owner)]
    void SearchAnswerRpc(short index, bool ok, byte contents, byte card)
    {
        waitingForHost = false;
        SearchableObject obj = SearchableObject.ByIndex(index);
        if (!ok || obj == null || !Alive)
        {
            IsBusy = false;
            if (Alive) SearchableObject.ShowToast("Someone already searched it.", new Color(0.85f, 0.82f, 0.75f), 2f);
            return;
        }
        StartCoroutine(SearchAction(obj, (SearchableObject.Contents)contents, (CardType)card));
    }

    /// <summary>A car key / garage remote stays in the cabinet (the player kept his other card).</summary>
    public void LeaveItemInCabinet(SearchableObject obj, CardType item) { ReopenRpc((short)obj.Index, (byte)item); }

    [Rpc(SendTo.Server)]
    void ReopenRpc(short index, byte card)
    {
        SearchableObject obj = SearchableObject.ByIndex(index);
        if (obj != null) obj.Reopen((CardType)card);
    }

    IEnumerator SearchAction(SearchableObject obj, SearchableObject.Contents contents, CardType card)
    {
        IsBusy = true;
        IsRunning = false;
        path = null;
        grid.ClearHighlights();

        // Turn towards the object, then stand still while searching.
        Vector3 look = obj.transform.position - transform.position;
        look.y = 0f;
        if (look.sqrMagnitude > 0.01f)
            yield return MoveTo(transform.position, Quaternion.LookRotation(look), 0.2f);
        yield return obj.SearchRoutine(this, contents, card);
        IsBusy = false;
    }

    /// <summary>Adds stamina (used by items found in cabinets).</summary>
    public void RestoreStamina(float amount)
    {
        Stamina = Mathf.Min(maxStamina, Stamina + amount);
        exhausted = false;
    }

    SearchableObject FindSearchable()
    {
        SearchableObject best = null;
        float bestDist = float.MaxValue;
        foreach (SearchableObject o in SearchableObject.All)
        {
            if (o.IsSearched || !o.IsInReach(Tile, grid)) continue;
            float d = Vector3.Distance(transform.position, o.transform.position);
            if (d < bestDist)
            {
                bestDist = d;
                best = o;
            }
        }
        return best;
    }

    // ------------------------------------------------------------------ hide / leave animations

    IEnumerator EnterAction(HidingSpot spot)
    {
        IsBusy = true;
        IsEnteringSpot = true;
        IsRunning = false;
        path = null;
        grid.ClearHighlights();
        CurrentSpot = spot;
        AudioManager.Play(AudioManager.Sfx.Rustle);

        // Glide straight from where we stand into the hide point (we may be on a tile next to the object).
        Tile = spot.Tile;
        yield return MoveTo(spot.hidePoint.position, spot.hidePoint.rotation, hideMoveTime * 1.5f);
        SetVisible(false);
        IsHidden = true;
        IsEnteringSpot = false;
        IsBusy = false;
    }

    IEnumerator ExitAction()
    {
        HidingSpot spot = CurrentSpot;
        if (spot == null || !TryGetExitTile(spot, out Vector2Int exitTile)) yield break; // killer is blocking the way out
        IsBusy = true;

        SetVisible(true);
        IsHidden = false;
        AudioManager.Play(AudioManager.Sfx.Rustle);
        yield return MoveTo(TilePosition(exitTile), spot.enterPoint.rotation, hideMoveTime);
        LeaveSpotRpc((short)spot.Index);
        CurrentSpot = null;
        Tile = exitTile;
        IsBusy = false;
    }

    // ------------------------------------------------------------------ helpers

    HidingSpot FindSpot()
    {
        // Same rule as the outline: on the spot's tile, next to it, or right next to the object.
        KillerAI killer = KillerAI.Instance;
        HidingSpot best = null;
        float bestDist = float.MaxValue;
        BlockedSpot = null;
        foreach (HidingSpot spot in HidingSpot.All)
        {
            if (spot.isOccupied || spot.HasDecoy || !spot.IsInReach(Tile, grid)) continue;
            if (spot.IsChecked) { BlockedSpot = spot; continue; } // searched spots can not be used any more
            if (killer != null && killer.CheckingSpot == spot) continue; // the killer is standing there
            float d = spot.Tile == Tile ? -1f : Vector3.Distance(transform.position, spot.transform.position);
            if (d < bestDist)
            {
                bestDist = d;
                best = spot;
            }
        }
        return best;
    }

    bool TryGetExitTile(HidingSpot spot, out Vector2Int tile)
    {
        Vector2Int killerTile = KillerAI.Instance ? KillerAI.Instance.Tile : new Vector2Int(-999, -999);
        tile = spot.Tile;
        if (tile != killerTile) return true;
        foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
        {
            Vector2Int n = spot.Tile + d;
            if (n != killerTile && grid.CanStep(spot.Tile, n))
            {
                tile = n;
                return true;
            }
        }
        return false;
    }

    IEnumerator MoveTo(Vector3 position, Quaternion rotation, float duration)
    {
        Vector3 startPos = transform.position;
        Quaternion startRot = transform.rotation;
        for (float t = 0f; t < 1f; t += Time.deltaTime / duration)
        {
            float k = Mathf.SmoothStep(0f, 1f, t);
            transform.SetPositionAndRotation(Vector3.Lerp(startPos, position, k), Quaternion.Slerp(startRot, rotation, k));
            yield return null;
        }
        transform.SetPositionAndRotation(position, rotation);
    }

    /// <summary>Shows or hides the player's mesh and personal light (the other players see it too).</summary>
    public void SetVisible(bool visible)
    {
        visibleSelf = visible;
    }
}
