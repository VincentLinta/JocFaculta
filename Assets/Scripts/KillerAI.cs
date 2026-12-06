using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Real-time clown killer. He is not in the level during the hiding phase.
/// When the chase phase starts (BeginHunt) he spawns on a random tile far from the players and visits
/// EVERY hiding spot once, nearest first. At each spot he stands still, raises a hand and a progress bar
/// fills above the spot (checkTime seconds). When the bar is full: if a player is inside, that player is
/// found; otherwise he walks to the next spot. A spot is never checked twice.
/// Two exceptions: if he sees a player in the open he chases and catches them, and if he sees a player
/// go into a spot he goes straight to that spot.
/// Network: he only thinks on the host and hunts every player still in the house. The other players get
/// his position and state through MatchNet and only show him.
/// </summary>
public class KillerAI : MonoBehaviour
{
    public enum State { Waiting, Search, Check, Chase }

    public static KillerAI Instance { get; private set; }

    [Header("Movement (world units per second, one tile = 2 units)")]
    public float walkSpeed = 6.5f;
    public float chaseSpeed = 7.5f;
    [Tooltip("Multiplies his walking and chasing speed (1 = the speeds above).")]
    public float speedMultiplier = 1.15f;

    [Header("Senses")]
    public float viewDistance = 13f;
    [Tooltip("Full width of the vision cone in degrees.")]
    public float viewAngle = 110f;
    public float eyeHeight = 2.4f;
    [Tooltip("What blocks line of sight.")]
    public LayerMask obstacleMask = 1;
    [Tooltip("Same room and this close (tiles) = he notices the player going into a spot, even from behind.")]
    public float sameRoomTiles = 5f;

    [Header("Checking a hiding spot")]
    [Tooltip("Seconds the progress bar takes to fill.")]
    public float checkTime = 2.5f;
    [Tooltip("Fortify card: the check of the spot you hide in takes this many times longer.")]
    public float fortifyMultiplier = 2.5f;
    [Tooltip("Fight Back card: chance (0-1) that the player beats the clown when he finds him.")]
    [Range(0f, 1f)] public float fightBackChance = 0.5f;
    [Tooltip("Escape card: the clown runs at this many times the player's WALK speed (2 x 4.5 = 9 m/s).")]
    public float escapeSpeedMultiplier = 2f;
    [Tooltip("In escape mode he runs at least this many times the player's run speed.")]
    public float escapeMinRunFactor = 1.1f;
    [Tooltip("How far the raised hand goes up (degrees).")]
    public float raiseAngle = 105f;

    [Header("Chasing a player he can see")]
    public float catchDistance = 2.2f;
    [Tooltip("Seconds without seeing the player before he goes back to checking spots.")]
    public float loseSightTime = 3f;

    [Header("Random spawn")]
    [Tooltip("Minimum path distance (tiles) from the players. 0 = anywhere.")]
    public int minSpawnDistance = 12;
    [Tooltip("Never spawn in a player's room or in a player's line of sight.")]
    public bool spawnSafetyChecks = true;

    [Header("Sounds")]
    [Tooltip("Distance walked per footstep sound.")]
    public float stepStride = 2.6f;
    [Tooltip("Seconds between clown horn honks (random between the two).")]
    public Vector2 honkInterval = new Vector2(6f, 12f);
    [Tooltip("Seconds between breaths (random between the two), only when he is close.")]
    public Vector2 breathInterval = new Vector2(3f, 5f);
    [Tooltip("He breathes when closer than this (world units).")]
    public float breathDistance = 26f;

    [Tooltip("Unused since the turn-based game was removed (kept so the scene keeps its data).")]
    public Transform[] waypoints;

    public State CurrentState { get; private set; } = State.Waiting;
    /// <summary>True once he has spawned (chase phase).</summary>
    public bool IsHunting => hunting;
    /// <summary>The tile he stands on (-999 before he spawns).</summary>
    public Vector2Int Tile => hunting && grid != null ? grid.WorldToTile(transform.position) : new Vector2Int(-999, -999);
    /// <summary>Flat distance to the local player (999 before he spawns). Used by the UI vignette and the heartbeat.</summary>
    public float DistanceToPlayer => DistanceTo(PlayerController.Instance);
    /// <summary>The spot being checked right now, or null.</summary>
    public HidingSpot CheckingSpot { get; private set; }
    /// <summary>0..1 fill of the check bar.</summary>
    public float CheckProgress { get; private set; }
    /// <summary>Did he see the local player go into his spot? (used by the UI and the music)</summary>
    public bool LastHideWitnessed => witnessedClient != ulong.MaxValue && witnessedClient == Net.LocalId;
    public string LastHideReason { get; private set; } = "none";

    GridManager grid;
    PlayerController chaseTarget;  // the player he is chasing (he saw them in the open)
    PlayerController escapeTarget; // the player running for the escape door
    ulong witnessedClient = ulong.MaxValue;
    Renderer[] renderers;
    Light[] lights;
    Transform armPivot;
    float armAngle;
    /// <summary>Set by KillerWalkAnimator: right arm swing (degrees) added while the arm is down.</summary>
    [System.NonSerialized] public float WalkArmSwing;

    bool hunting;
    // Spots still to be checked. He always walks to one of the NEAREST ones (see GoToNextSpot).
    readonly List<HidingSpot> queue = new List<HidingSpot>();
    // Urgent spots (a decoy, a spot he saw someone enter) that are checked before the nearest ones.
    readonly List<HidingSpot> priority = new List<HidingSpot>();
    [Tooltip("He picks his next spot at random among this many of the nearest unchecked spots, so he does not skip past hiding places.")]
    public int nearestPool = 3;
    HidingSpot targetSpot;
    HidingSpot lureSpot;    // a Decoy card was placed here: he goes there first
    HidingSpot pendingLure; // decoy placed before he spawned
    float stunTimer;
    GameObject stunStars;
    /// <summary>True while he is stunned (flashbang).</summary>
    public bool IsStunned => stunTimer > 0f;
    HidingSpot witnessedSpot;
    List<Vector2Int> path;
    int pathIndex;
    float checkTimer;
    float currentCheckTime;
    /// <summary>True while he searches a player's spot and a Fortify card slows him down.</summary>
    public bool CheckFortified { get; private set; }
    /// <summary>True after an Escape card was used: he always knows where the runner is and rushes them.</summary>
    public bool EscapeMode { get; private set; }
    float searchSoundTimer;
    float chaseLoseTimer;
    float repathTimer;
    Vector2Int lastSeenTile;
    float stepAccum;
    float nextHonk;
    float nextBreath;

    void Awake() { Instance = this; }

    void Start()
    {
        grid = GridManager.Instance;

        renderers = GetComponentsInChildren<Renderer>(true);
        lights = GetComponentsInChildren<Light>(true);
        SetupArm();

        // Walk animation is added automatically, no manual setup needed.
        Transform vis = transform.Find("Visual");
        if (vis != null && vis.GetComponent<KillerWalkAnimator>() == null)
            vis.gameObject.AddComponent<KillerWalkAnimator>();

        // Not in the level until the chase phase starts: invisible and parked under the map.
        SetVisible(false);
        transform.position = new Vector3(0f, -100f, 0f);
        netPos = transform.position;
    }

    /// <summary>Flat distance to a player (999 before he spawns).</summary>
    public float DistanceTo(PlayerController p)
    {
        if (!hunting || p == null) return 999f;
        Vector3 flat = p.transform.position - transform.position;
        flat.y = 0f;
        return flat.magnitude;
    }

    /// <summary>The players he can still find: alive and in the house.</summary>
    static IEnumerable<PlayerController> Targets
    {
        get { foreach (PlayerController p in PlayerController.All) if (p != null && p.InHouse) yield return p; }
    }

    void Update()
    {
        if (Net.IsClientOnly) { ClientUpdate(); return; }
        if (GameManager.Instance != null && GameManager.Instance.FightBackActive) return; // he waits for the coin
        if (!hunting) return;

        GameManager gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying || gm.SimPaused) return;
        if (gm.PoliceArriving) return; // the police are here: he does nothing
        float dt = Time.deltaTime;

        // Stunned (flashbang): he stands still (and cannot catch anyone).
        if (stunTimer > 0f)
        {
            stunTimer -= dt;
            if (stunStars != null) stunStars.transform.Rotate(0f, 420f * dt, 0f, Space.Self);
            if (stunTimer <= 0f) EndStun();
            UpdateArm(dt);
            return;
        }

        if (EscapeMode)
        {
            UpdateEscapeChase(dt);
            UpdateArm(dt);
            UpdateIdleSounds();
            return;
        }

        // Seeing a player in the open always starts a chase (he keeps his current target while he sees it).
        bool sees;
        if (CurrentState == State.Chase && chaseTarget != null && CanSee(chaseTarget)) sees = true;
        else
        {
            PlayerController seen = SeenPlayer();
            sees = seen != null;
            if (seen != null && CurrentState != State.Chase) EnterChase(seen);
            else if (seen != null) chaseTarget = seen;
        }

        switch (CurrentState)
        {
            case State.Search: UpdateSearch(dt); break;
            case State.Check: UpdateCheck(dt); break;
            case State.Chase: UpdateChase(dt, sees); break;
        }

        UpdateArm(dt);
        UpdateIdleSounds();
    }

    // ------------------------------------------------------------------ police

    /// <summary>The police arrived: the clown runs away (he leaves the level, like before the hunt).</summary>
    public void FleeFromPolice()
    {
        ResetForRound();
    }

    /// <summary>
    /// He leaves the level and forgets this round (end of a round). Checked spots stay checked:
    /// next round he only searches the spots that are left.
    /// </summary>
    public void ResetForRound()
    {
        hunting = false;
        EscapeMode = false;
        chaseTarget = null;
        escapeTarget = null;
        targetSpot = null;
        CheckingSpot = null;
        CheckProgress = 0f;
        CheckFortified = false;
        CurrentState = State.Waiting;
        queue.Clear();
        priority.Clear();
        witnessedSpot = null;
        lureSpot = null;
        pendingLure = null;
        path = null;
        witnessedClient = ulong.MaxValue;
        EndStun();
        SetVisible(false);
        transform.position = new Vector3(0f, -100f, 0f);
    }

    // ------------------------------------------------------------------ catching a player

    /// <summary>
    /// The clown has found a player. With a Fight Back card the player gets a coin flip
    /// (fightBackChance): win and the clown runs away, lose and the player is out.
    /// </summary>
    void CatchPlayer(PlayerController p, string message)
    {
        GameManager gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying || gm.FightBackActive || p == null || !p.Alive) return;
        if (p.NetCard == CardType.FightBack)
        {
            p.ConsumeCardRpc((byte)CardType.FightBack);
            bool won = Random.value < fightBackChance;
            Debug.Log($"[FightBack] {p.DisplayName} fights back: {(won ? "WON" : "LOST")}");
            gm.StartFightBack(p, won, "You fought back and beat the clown! He ran away.", "You fought back... but the clown won.");
            return;
        }
        gm.PlayerCaught(p, message);
    }

    // ------------------------------------------------------------------ escape card

    /// <summary>Called when a player uses an Escape card: drop everything and run at that player.</summary>
    public void BeginEscapeChase(PlayerController runner)
    {
        if (!hunting || EscapeMode || runner == null) return;
        EscapeMode = true;
        escapeTarget = runner;
        targetSpot = null;
        CheckingSpot = null;
        CheckProgress = 0f;
        CheckFortified = false;
        CurrentState = State.Chase;
        repathTimer = 0f;
        path = null;
        NetFx.Play(AudioManager.Sfx.DangerSting);
        NetFx.PlayAt(AudioManager.Sfx.KillerHonk, transform.position);
    }

    /// <summary>The runner got out (or was caught): back to checking spots for the others.</summary>
    public void EndEscapeChase()
    {
        if (!EscapeMode) return;
        EscapeMode = false;
        escapeTarget = null;
        path = null;
        if (hunting) GoToNextSpot();
    }

    void UpdateEscapeChase(float dt)
    {
        PlayerController player = escapeTarget;
        if (player == null || !player.InHouse) { EndEscapeChase(); return; }
        float speed = Mathf.Max(player.walkSpeed * escapeSpeedMultiplier, player.runSpeed * escapeMinRunFactor); // 9 m/s with the default speeds
        repathTimer -= dt;
        if (repathTimer <= 0f || path == null)
        {
            repathTimer = 0.25f;
            path = grid.FindPath(CurrentTile, player.Tile);
            pathIndex = 0;
        }
        if (path != null) Follow(speed, dt);

        Vector3 flat = player.transform.position - transform.position;
        flat.y = 0f;
        // Close AND nothing in between: never through a wall (same tile, or a clear line between the two tiles).
        bool reach = CurrentTile == player.Tile || grid.LineOfSight(CurrentTile, player.Tile);
        if (!player.IsHidden && flat.magnitude < catchDistance && reach)
        {
            FaceTowards(player.transform.position);
            CatchPlayer(player, "The clown caught you.");
            if (!player.Alive) EndEscapeChase();
        }
    }

    // ------------------------------------------------------------------ hunt start

    /// <summary>
    /// Called by the GameManager when the chase phase starts. exposed = players who are not hidden:
    /// the clown appears right next to the first one and catches them on the spot, then searches for the rest.
    /// </summary>
    public void BeginHunt(List<PlayerController> exposed)
    {
        if (hunting || grid == null) return;
        var starts = new List<Vector2Int>();
        foreach (PlayerController p in Targets) starts.Add(p.Tile);
        if (starts.Count == 0) return;
        hunting = true;
        EndStun();

        if (exposed != null && exposed.Count > 0)
        {
            PlayerController first = exposed[0];
            Vector2Int at = first.Tile;
            foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                if (grid.CanStep(first.Tile, first.Tile + d)) { at = first.Tile + d; break; }
            transform.position = grid.TileCenter(at);
            SetVisible(true);
            FaceTowards(first.transform.position);
            NetFx.Play(AudioManager.Sfx.KillerSpawn);
            NetFx.PlayAt(AudioManager.Sfx.KillerHonk, transform.position);
            PrepareSearch();
            foreach (PlayerController p in exposed) CatchPlayer(p, "You were not hidden when the clown arrived.");
            if (hunting && CurrentState == State.Waiting) GoToNextSpot(); // the others are still hiding
            return;
        }

        Vector2Int spawn = PickSpawnTile(starts);
        transform.position = grid.TileCenter(spawn);
        transform.rotation = Quaternion.Euler(0f, Random.Range(0, 4) * 90f, 0f);
        SetVisible(true);
        PrepareSearch();
        NetFx.Play(AudioManager.Sfx.KillerSpawn);
        Debug.Log($"[Killer] Spawned on tile {spawn}; {queue.Count} hiding spots to check, nearest first.");
        GoToNextSpot();
    }

    /// <summary>Every spot that is still unchecked, once. The order is decided on the way: always one of the nearest.</summary>
    void PrepareSearch()
    {
        queue.Clear();
        priority.Clear();
        foreach (HidingSpot s in HidingSpot.All) if (s.enterPoint != null && !s.IsChecked) queue.Add(s);

        if (pendingLure != null)
        {
            priority.Insert(0, pendingLure);
            lureSpot = pendingLure;
            pendingLure = null;
        }

        nextHonk = Time.time + Random.Range(honkInterval.x, honkInterval.y);
        nextBreath = Time.time + Random.Range(breathInterval.x, breathInterval.y);
    }

    // ------------------------------------------------------------------ search / check

    Vector2Int CurrentTile => grid.WorldToTile(transform.position);

    /// <summary>
    /// Picks the next spot: urgent ones first (decoy, a spot he saw someone enter), otherwise one of the
    /// <see cref="nearestPool"/> nearest unchecked spots by walking distance. Spots he cannot reach are dropped.
    /// </summary>
    void GoToNextSpot()
    {
        CheckingSpot = null;
        CheckProgress = 0f;
        targetSpot = null;
        chaseTarget = null;
        path = null;
        pathIndex = 0;
        CurrentState = State.Search;

        // 1) Urgent spots.
        while (priority.Count > 0)
        {
            HidingSpot s = priority[0];
            priority.RemoveAt(0);
            if (s == null || (s.IsChecked && s != witnessedSpot)) continue; // a decoy on a searched spot does nothing
            List<Vector2Int> p = grid.FindPath(CurrentTile, s.Tile);
            if (p == null) // unreachable
            {
                if (s == lureSpot) { s.RemoveDecoy(); lureSpot = null; }
                continue;
            }
            queue.Remove(s);
            targetSpot = s;
            path = p;
            return;
        }

        // 2) The nearest unchecked spots (by path length); pick one of them at random.
        var near = new List<KeyValuePair<HidingSpot, List<Vector2Int>>>();
        for (int i = queue.Count - 1; i >= 0; i--)
        {
            HidingSpot s = queue[i];
            if (s == null || s.IsChecked) { queue.RemoveAt(i); continue; }
            List<Vector2Int> p = grid.FindPath(CurrentTile, s.Tile);
            if (p == null) { queue.RemoveAt(i); continue; } // unreachable
            near.Add(new KeyValuePair<HidingSpot, List<Vector2Int>>(s, p));
        }
        if (near.Count == 0) return; // No spot left: he just stands there until the timer ends.

        near.Sort((x, y) => x.Value.Count.CompareTo(y.Value.Count));
        int pool = Mathf.Clamp(nearestPool, 1, near.Count);
        KeyValuePair<HidingSpot, List<Vector2Int>> pick = near[Random.Range(0, pool)];
        queue.Remove(pick.Key);
        targetSpot = pick.Key;
        path = pick.Value;
    }

    /// <summary>A spot he had picked but did not reach goes back to the pool of spots still to check.</summary>
    void ReturnToPool(HidingSpot spot)
    {
        if (spot == null) return;
        // A spot he saw someone enter / a decoy stays urgent, so it is not forgotten after an interruption.
        if (spot == witnessedSpot || spot == lureSpot)
        {
            if (!priority.Contains(spot)) priority.Insert(0, spot);
            return;
        }
        if (!queue.Contains(spot)) queue.Add(spot);
    }

    void UpdateSearch(float dt)
    {
        if (targetSpot == null || path == null) return;
        if (Follow(walkSpeed * speedMultiplier, dt)) ArriveAtSpot();
    }

    void ArriveAtSpot()
    {
        CurrentState = State.Check;
        CheckingSpot = targetSpot;
        checkTimer = 0f;
        CheckProgress = 0f;
        searchSoundTimer = 0f;

        // Fortify card: if a player is hiding right here, they spend one card to make the check slower.
        currentCheckTime = checkTime;
        CheckFortified = false;
        PlayerController inside = targetSpot != null ? targetSpot.Occupant : null;
        if (inside != null && inside.IsHidden && inside.NetCard == CardType.Fortify)
        {
            inside.ConsumeCardRpc((byte)CardType.Fortify);
            currentCheckTime = checkTime * fortifyMultiplier;
            CheckFortified = true;
        }
        FaceTowards(targetSpot.transform.position);
    }

    void UpdateCheck(float dt)
    {
        if (CheckingSpot == null)
        {
            GoToNextSpot();
            return;
        }
        checkTimer += dt;
        CheckProgress = Mathf.Clamp01(checkTimer / currentCheckTime);

        // Rummaging / creaking sound while the bar fills.
        searchSoundTimer -= dt;
        if (searchSoundTimer <= 0f)
        {
            NetFx.PlayAt(AudioManager.Sfx.KillerSearch, transform.position);
            searchSoundTimer = 0.95f;
        }

        if (checkTimer >= currentCheckTime) FinishCheck();
    }

    void FinishCheck()
    {
        HidingSpot spot = CheckingSpot;
        spot.MarkChecked();
        if (spot == witnessedSpot) witnessedSpot = null;
        if (spot == lureSpot) lureSpot = null;
        spot.RemoveDecoy();
        CheckingSpot = null;
        CheckProgress = 0f;
        CheckFortified = false;

        PlayerController inside = spot.Occupant;
        if (inside != null)
        {
            CatchPlayer(inside, "The clown found your hiding spot.");
            if (!hunting || (GameManager.Instance != null && GameManager.Instance.FightBackActive)) return;
        }
        GoToNextSpot();
    }

    // ------------------------------------------------------------------ chase (he sees a player in the open)

    void EnterChase(PlayerController target)
    {
        // Remember the spot he was heading to / checking: it still has to be checked later.
        HidingSpot interrupted = CheckingSpot != null ? CheckingSpot : targetSpot;
        if (interrupted != null && (!interrupted.IsChecked || interrupted == witnessedSpot)) ReturnToPool(interrupted);
        targetSpot = null;
        CheckingSpot = null;
        CheckProgress = 0f;

        chaseTarget = target;
        CurrentState = State.Chase;
        chaseLoseTimer = loseSightTime;
        repathTimer = 0f;
        path = null;
        lastSeenTile = target.Tile;
        NetFx.Play(AudioManager.Sfx.DangerSting); // spotted!
        NetFx.PlayAt(AudioManager.Sfx.KillerHonk, transform.position);
    }

    void UpdateChase(float dt, bool sees)
    {
        PlayerController player = chaseTarget;
        if (player == null || !player.InHouse)
        {
            GoToNextSpot(); // caught / got away: back to checking spots
            return;
        }
        if (sees)
        {
            chaseLoseTimer = loseSightTime;
            lastSeenTile = player.Tile;
        }
        else chaseLoseTimer -= dt;

        // He saw the player go into a spot: no need to wait, go and open it.
        bool sawHide = !sees && witnessedSpot != null && player.IsHidden;
        if (chaseLoseTimer <= 0f || sawHide)
        {
            GoToNextSpot(); // lost the player: back to checking spots
            return;
        }

        repathTimer -= dt;
        if (repathTimer <= 0f || path == null)
        {
            repathTimer = 0.3f;
            path = grid.FindPath(CurrentTile, lastSeenTile);
            pathIndex = 0;
        }
        if (path != null) Follow(chaseSpeed * speedMultiplier, dt);

        Vector3 flat = player.transform.position - transform.position;
        flat.y = 0f;
        if (sees && !player.IsHidden && flat.magnitude < catchDistance)
        {
            FaceTowards(player.transform.position);
            CatchPlayer(player, "The clown caught you.");
        }
    }

    // ------------------------------------------------------------------ movement helpers

    /// <summary>Walks along the path. Returns true when the end of the path is reached.</summary>
    bool Follow(float speed, float dt)
    {
        if (path == null) return true;
        float move = speed * dt;
        Vector3 before = transform.position;

        while (move > 0f && pathIndex < path.Count)
        {
            Vector3 target = grid.TileCenter(path[pathIndex]);
            target.y = transform.position.y;
            Vector3 to = target - transform.position;
            to.y = 0f;
            float d = to.magnitude;
            if (d > 0.001f)
            {
                Quaternion want = Quaternion.LookRotation(to);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, want, 540f * dt);
            }
            if (d <= move)
            {
                transform.position = target;
                move -= d;
                pathIndex++;
            }
            else
            {
                transform.position += to / d * move;
                move = 0f;
            }
        }

        // Heavy footsteps.
        stepAccum += Vector3.Distance(before, transform.position);
        if (stepAccum >= stepStride)
        {
            stepAccum = 0f;
            NetFx.PlayAt(AudioManager.Sfx.KillerStep, transform.position);
        }

        return pathIndex >= path.Count;
    }

    void FaceTowards(Vector3 p)
    {
        Vector3 look = p - transform.position;
        look.y = 0f;
        if (look.sqrMagnitude > 0.01f) transform.rotation = Quaternion.LookRotation(look);
    }

    void UpdateIdleSounds()
    {
        float now = Time.time;
        if (now >= nextHonk)
        {
            nextHonk = now + Random.Range(honkInterval.x, honkInterval.y);
            if (CurrentState != State.Chase) NetFx.PlayAt(AudioManager.Sfx.KillerHonk, transform.position);
        }
        if (now >= nextBreath)
        {
            nextBreath = now + Random.Range(breathInterval.x, breathInterval.y);
            if (NearestTargetDistance() < breathDistance) NetFx.PlayAt(AudioManager.Sfx.KillerBreath, transform.position);
        }
    }

    // ------------------------------------------------------------------ model: visibility + raised hand

    void SetVisible(bool visible)
    {
        if (renderers != null) foreach (Renderer r in renderers) if (r) r.enabled = visible;
        if (lights != null) foreach (Light l in lights) if (l) l.enabled = visible;
    }

    /// <summary>Puts the right arm and glove under a shoulder pivot so the hand can be raised.</summary>
    void SetupArm()
    {
        Transform visual = transform.Find("Visual");
        if (visual == null) return;
        Transform arm = visual.Find("ArmR");
        if (arm == null) return;
        Transform glove = visual.Find("GloveR");

        var pivot = new GameObject("ArmRPivot").transform;
        pivot.SetParent(visual, false);
        pivot.localPosition = new Vector3(0.6f, 2.0f, 0.02f); // shoulder
        pivot.localRotation = Quaternion.identity;
        arm.SetParent(pivot, true);
        if (glove != null) glove.SetParent(pivot, true);
        armPivot = pivot;
    }

    void UpdateArm(float dt)
    {
        if (armPivot == null) return;
        bool raised = CurrentState == State.Check;
        float target = raised ? -raiseAngle : 0f;
        armAngle = Mathf.MoveTowards(armAngle, target, 420f * dt);
        // Small searching wobble once the hand is up.
        float wobble = raised && Mathf.Abs(armAngle - target) < 1f ? Mathf.Sin(Time.time * 10f) * 9f : 0f;
        float walk = raised ? 0f : WalkArmSwing * Mathf.Clamp01(1f - Mathf.Abs(armAngle) / 20f);
        armPivot.localRotation = Quaternion.Euler(armAngle + wobble + walk, 0f, 0f);
    }

    // ------------------------------------------------------------------ senses / rules

    float NearestTargetDistance()
    {
        float best = 999f;
        foreach (PlayerController p in Targets) best = Mathf.Min(best, DistanceTo(p));
        return best;
    }

    /// <summary>The nearest player he can see in the open, or null.</summary>
    PlayerController SeenPlayer()
    {
        PlayerController best = null;
        float bestDist = float.MaxValue;
        foreach (PlayerController p in Targets)
        {
            if (!CanSee(p)) continue;
            float d = DistanceTo(p);
            if (d < bestDist) { bestDist = d; best = p; }
        }
        return best;
    }

    /// <summary>True if the player is out in the open, inside the vision cone, with a clear line of sight.</summary>
    public bool CanSee(PlayerController player)
    {
        if (!hunting || player == null || !player.InHouse || player.IsHidden || grid == null) return false;

        Vector3 eye = transform.position + Vector3.up * eyeHeight;
        Vector3 target = grid.TileCenter(player.Tile) + Vector3.up * 1.5f;
        Vector3 toTarget = target - eye;
        if (toTarget.magnitude > viewDistance) return false;

        Vector3 flat = Vector3.ProjectOnPlane(toTarget, Vector3.up);
        bool veryClose = flat.magnitude < 1.6f * grid.tileSize; // senses you on any touching tile
        if (!veryClose && Vector3.Angle(transform.forward, flat) > viewAngle * 0.5f) return false;

        // Walls and big props block sight (other players do not).
        if (Physics.Linecast(eye, target, out RaycastHit hit, obstacleMask, QueryTriggerInteraction.Ignore)
            && hit.transform.GetComponentInParent<PlayerController>() == null)
            return false;

        return true;
    }

    /// <summary>
    /// A Decoy card was placed at this spot: he goes straight there, then carries on with his normal search.
    /// </summary>
    public void LureTo(HidingSpot spot)
    {
        if (spot == null || EscapeMode || spot.IsChecked) return;
        if (!hunting)
        {
            pendingLure = spot; // he heads there first as soon as he spawns
            return;
        }
        lureSpot = spot;
        queue.Remove(spot);
        if (CurrentState == State.Search && targetSpot != null && targetSpot != spot) ReturnToPool(targetSpot);
        priority.Remove(spot);
        priority.Insert(0, spot);
        // Walking to another spot: turn around now. Busy checking or chasing: he gets there afterwards.
        if (CurrentState == State.Search) GoToNextSpot();
    }

    /// <summary>
    /// Flashbang: blinds him for a few seconds (he stands still, like when stunned) and drops the search of the
    /// spot he was at, so the player gets away.
    /// </summary>
    public void Flash(float seconds)
    {
        if (!hunting) return;
        // He drops the spot he was going to / checking (the player's own spot is marked searched by the player)
        // and moves on to the next one once the stun ends.
        if (CurrentState == State.Check || CurrentState == State.Search)
        {
            if (CurrentState == State.Search && targetSpot != null && !targetSpot.IsChecked) ReturnToPool(targetSpot);
            CheckingSpot = null;
            targetSpot = null;
            path = null;
            CurrentState = State.Search;
        }
        CheckProgress = 0f;
        CheckFortified = false;
        Stun(seconds);
    }

    /// <summary>Freezes him for a few seconds (stars spin over his head).</summary>
    public void Stun(float seconds)
    {
        if (!hunting) return;
        stunTimer = Mathf.Max(stunTimer, seconds);
        if (stunStars == null) BuildStars();
        NetFx.PlayAt(AudioManager.Sfx.KillerHonk, transform.position);
    }

    void EndStun()
    {
        stunTimer = 0f;
        if (stunStars != null) Destroy(stunStars);
        stunStars = null;
        if (hunting && !EscapeMode && CurrentState == State.Search && targetSpot == null) GoToNextSpot();
    }

    void BuildStars()
    {
        stunStars = new GameObject("StunStars");
        stunStars.transform.SetParent(transform, false);
        stunStars.transform.localPosition = new Vector3(0f, 3.4f, 0f);
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var mat = new Material(sh);
        Color c = new Color(1f, 0.9f, 0.25f);
        mat.color = c;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
        for (int i = 0; i < 3; i++)
        {
            GameObject s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            s.transform.SetParent(stunStars.transform, false);
            float a = i * Mathf.PI * 2f / 3f;
            s.transform.localPosition = new Vector3(Mathf.Cos(a) * 0.7f, 0f, Mathf.Sin(a) * 0.7f);
            s.transform.localScale = Vector3.one * 0.3f;
            s.GetComponent<Renderer>().sharedMaterial = mat;
            Destroy(s.GetComponent<Collider>());
        }
    }

    /// <summary>
    /// Called (on the host) when a player starts hiding (fromTile = where they stood).
    /// If the killer is hunting and saw them go in, he goes straight to that spot, even if it was checked before.
    /// </summary>
    public void NotifyPlayerHid(HidingSpot spot, Vector2Int fromTile, PlayerController hider)
    {
        if (hider != null && witnessedClient == hider.OwnerClientId) witnessedClient = ulong.MaxValue;
        LastHideReason = "none";
        if (!hunting || spot == null || grid == null) return;
        if (stunTimer > 0f || EscapeMode) return; // blinded / stunned: he sees nothing; escape mode: he only chases

        string reason = WitnessReason(fromTile) ?? WitnessReason(spot.Tile);
        LastHideReason = reason ?? "none";
        Debug.Log($"Hide witnessed: {(reason != null).ToString().ToLower()}, reason: {LastHideReason}, killer tile {Tile}, player tile {fromTile} (spot {spot.name} tile {spot.Tile})");
        if (reason == null) return;
        if (hider != null) witnessedClient = hider.OwnerClientId;

        witnessedSpot = spot;
        queue.Remove(spot);
        if (CurrentState == State.Search && targetSpot != null && targetSpot != spot) ReturnToPool(targetSpot);
        priority.Remove(spot);
        priority.Insert(0, spot);
        // Busy checking another spot: he finishes that first. Otherwise he turns around now.
        if (CurrentState == State.Search || CurrentState == State.Chase) GoToNextSpot();
    }

    /// <summary>
    /// Why the killer notices a player on tile t, or null if he does not:
    /// "line of sight" = tile line of sight inside the vision range and cone,
    /// "same room nearby" = same room, within sameRoomTiles (even from behind).
    /// </summary>
    string WitnessReason(Vector2Int t)
    {
        if (grid == null) return null;
        Vector2Int me = Tile;
        float d = Vector2Int.Distance(me, t);
        if (!grid.LineOfSight(me, t)) return null;

        if (d <= viewDistance / grid.tileSize)
        {
            Vector3 dir = grid.TileCenter(t) - grid.TileCenter(me);
            dir.y = 0f;
            if (d <= 1.01f || Vector3.Angle(transform.forward, dir) <= viewAngle * 0.5f) return "line of sight";
        }

        int room = grid.RoomOf(t);
        if (d <= sameRoomTiles && room >= 0 && room == grid.RoomOf(me)) return "same room nearby";
        return null;
    }

    // ------------------------------------------------------------------ random spawn

    /// <summary>
    /// Random free, reachable tile that is not a hiding-spot / exit tile, at least minSpawnDistance path tiles
    /// from every player, and (if spawnSafetyChecks) not in a player's room and not in a player's line of sight.
    /// </summary>
    Vector2Int PickSpawnTile(List<Vector2Int> starts)
    {
        // Path distance (tiles) from the nearest player.
        var dist = new Dictionary<Vector2Int, int>();
        var queueTiles = new Queue<Vector2Int>();
        foreach (Vector2Int st in starts)
            if (!dist.ContainsKey(st)) { dist[st] = 0; queueTiles.Enqueue(st); }
        Vector2Int[] dirs = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
        while (queueTiles.Count > 0)
        {
            Vector2Int c = queueTiles.Dequeue();
            foreach (Vector2Int d in dirs)
            {
                Vector2Int n = c + d;
                if (dist.ContainsKey(n) || !grid.CanStep(c, n)) continue;
                dist[n] = dist[c] + 1;
                queueTiles.Enqueue(n);
            }
        }

        var excluded = new HashSet<Vector2Int>(starts);
        foreach (HidingSpot s in HidingSpot.All)
        {
            if (s.enterPoint == null) continue;
            Vector2Int st = grid.NearestWalkable(grid.WorldToTile(s.enterPoint.position));
            excluded.Add(st);
            foreach (Vector2Int d in dirs) excluded.Add(st + d); // spot tiles can shift by one when claimed
        }
        foreach (ExitDoor e in ExitDoor.All)
            foreach (Vector2Int t in dist.Keys)
            {
                Vector3 off = grid.TileCenter(t) - e.transform.position;
                off.y = 0f;
                if (off.magnitude < grid.tileSize * 1.5f) excluded.Add(t);
            }

        var startRooms = new HashSet<int>();
        foreach (Vector2Int st in starts) startRooms.Add(grid.RoomOf(st));
        var safe = new List<Vector2Int>();
        var anyFree = new List<Vector2Int>();
        foreach (var kv in dist)
        {
            if (excluded.Contains(kv.Key)) continue;
            anyFree.Add(kv.Key);
            if (kv.Value < minSpawnDistance) continue;
            if (spawnSafetyChecks && (startRooms.Contains(grid.RoomOf(kv.Key)) || SeesAny(kv.Key, starts))) continue;
            safe.Add(kv.Key);
        }

        List<Vector2Int> pool = safe.Count > 0 ? safe : anyFree;
        if (pool.Count == 0) return grid.NearestWalkable(starts[0]);
        Vector2Int pick = pool[Random.Range(0, pool.Count)];
        Debug.Log($"[Killer] Spawn tile {pick}, path distance {dist[pick]} from the nearest player, safe candidates {safe.Count}");
        return pick;
    }

    bool SeesAny(Vector2Int t, List<Vector2Int> starts)
    {
        foreach (Vector2Int st in starts) if (grid.LineOfSight(t, st)) return true;
        return false;
    }

    // ------------------------------------------------------------------ network mirror

    const byte KHunting = 1, KFortified = 2, KEscape = 4, KStunned = 8;
    Vector3 netPos;
    float netYaw;

    /// <summary>Host: his state for the other players.</summary>
    public void WriteNet(MatchNet net)
    {
        if ((net.KillerPos.Value - transform.position).sqrMagnitude > 0.0001f) net.KillerPos.Value = transform.position;
        float yaw = transform.eulerAngles.y;
        if (Mathf.Abs(Mathf.DeltaAngle(net.KillerYaw.Value, yaw)) > 0.5f) net.KillerYaw.Value = yaw;
        byte f = (byte)((hunting ? KHunting : 0) | (CheckFortified ? KFortified : 0) | (EscapeMode ? KEscape : 0) | (stunTimer > 0f ? KStunned : 0));
        if (net.KillerFlags.Value != f) net.KillerFlags.Value = f;
        if (net.KillerState.Value != (byte)CurrentState) net.KillerState.Value = (byte)CurrentState;
        short spot = (short)(CheckingSpot != null ? CheckingSpot.Index : -1);
        if (net.CheckingSpot.Value != spot) net.CheckingSpot.Value = spot;
        if (Mathf.Abs(net.CheckProgress.Value - CheckProgress) > 0.02f || (CheckProgress == 0f && net.CheckProgress.Value != 0f))
            net.CheckProgress.Value = CheckProgress;
        if (net.Witnessed.Value != witnessedClient) net.Witnessed.Value = witnessedClient;
    }

    /// <summary>Other players: takes his state from the host.</summary>
    public void ReadNet(MatchNet net)
    {
        byte f = net.KillerFlags.Value;
        bool wasHunting = hunting;
        hunting = (f & KHunting) != 0;
        CheckFortified = (f & KFortified) != 0;
        EscapeMode = (f & KEscape) != 0;
        bool stunned = (f & KStunned) != 0;
        stunTimer = stunned ? 1f : 0f;
        if (stunned && stunStars == null) BuildStars();
        else if (!stunned && stunStars != null) { Destroy(stunStars); stunStars = null; }
        CurrentState = (State)net.KillerState.Value;
        CheckingSpot = HidingSpot.ByIndex(net.CheckingSpot.Value);
        CheckProgress = net.CheckProgress.Value;
        witnessedClient = net.Witnessed.Value;
        netPos = net.KillerPos.Value;
        netYaw = net.KillerYaw.Value;
        if (hunting != wasHunting)
        {
            SetVisible(hunting);
            transform.position = netPos; // appears / leaves: no sliding
        }
    }

    /// <summary>Other players: glide to the host's position, animate the arm and the stars.</summary>
    void ClientUpdate()
    {
        float dt = Time.deltaTime;
        if ((transform.position - netPos).sqrMagnitude > 16f) transform.position = netPos; // big jump: teleport
        else transform.position = Vector3.Lerp(transform.position, netPos, 1f - Mathf.Exp(-14f * dt));
        transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.Euler(0f, netYaw, 0f), 1f - Mathf.Exp(-14f * dt));
        if (stunStars != null) stunStars.transform.Rotate(0f, 420f * dt, 0f, Space.Self);
        UpdateArm(dt);
    }
}
