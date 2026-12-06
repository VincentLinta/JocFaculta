using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Holds the game state. The game is an endless series of rounds:
///   1. Hiding: the players have hideTime seconds to find a hiding spot (the killer is not in the level yet).
///      The phase ends when every player in the house has been hidden for hiddenSettleTime seconds, or when the time runs out.
///      A player who is not hidden when the clown arrives is caught on the spot.
///   2. Chase: the killer spawns and checks the hiding spots that are still unchecked. The search lasts
///      chaseTime + chaseTimeStep * (round - 1) seconds.
///   3. Police: the police come in, the clown runs away, the officers leave, and the next round starts.
/// Checked hiding spots, the held card and the items left in the car carry over between rounds. Cabinets refill every round.
/// Solo: the game ends when the player is caught. Score = rounds survived (best score saved in PlayerPrefs).
/// Online (2-4 players): a caught player watches the others; the last player alive wins.
/// Network: the rules only run on the host (solo is a host too). The other players copy the state through MatchNet.
/// </summary>
[DefaultExecutionOrder(-100)]
public class GameManager : MonoBehaviour
{
    public enum GameState { Menu, Playing, Lost }
    public enum Phase { Hiding, Chase }

    public static GameManager Instance { get; private set; }

    /// <summary>Set before reloading the scene to start a solo game right away (Play Again), skipping the main menu.</summary>
    public static bool SkipMenu;

    const string BestKey = "MS_BestRounds";

    [Header("Phases")]
    [Tooltip("Seconds the players have to hide before the killer arrives (every round).")]
    public float hideTime = 60f;
    [Tooltip("Seconds the killer searches in round 1.")]
    public float chaseTime = 30f;
    [Tooltip("The search lasts this many seconds longer every round.")]
    public float chaseTimeStep = 10f;
    [Tooltip("The hiding phase ends this many seconds after every player is fully hidden.")]
    public float hiddenSettleTime = 2f;

    [Header("Old key / exit goal")]
    [Tooltip("Off = the keys and exits of the old turn-based game are switched off (the goal is just to survive).")]
    public bool useKeysAndExits = false;
    public int keysRequired = 3;

    [Header("Brightness (kept for the scene data; the look now comes from SunsetLighting)")]
    public bool brightenScene = false;
    public Color ambientColor = new Color(0.40f, 0.40f, 0.46f);
    public float sunIntensity = 0.7f;
    public float lampIntensityMultiplier = 2f;
    public float lampRangeMultiplier = 1.4f;
    public Color fogColor = new Color(0.12f, 0.13f, 0.18f);
    public float fogStart = 45f;
    public float fogEnd = 130f;

    public GameState State { get; private set; } = GameState.Menu;
    public Phase CurrentPhase { get; private set; } = Phase.Hiding;

    /// <summary>The round being played (starts at 1).</summary>
    public int Round { get; private set; } = 1;
    /// <summary>Rounds the player got through.</summary>
    public int RoundsSurvived => Round - 1;
    public int BestRounds { get; private set; }
    /// <summary>True when the last death beat the best score.</summary>
    public bool NewRecord { get; private set; }
    /// <summary>Search time of the current round.</summary>
    public float ChaseTimeThisRound => chaseTime + chaseTimeStep * (Round - 1);

    // ------------------------------------------------------------------ players

    /// <summary>How many players started this match (1 = solo rules).</summary>
    public int MatchPlayers { get; private set; } = 1;
    /// <summary>True when the match was started with two or more players (last alive wins).</summary>
    public bool IsVersus => MatchPlayers > 1;
    /// <summary>Online match over: the winner's client id (ulong.MaxValue = nobody survived).</summary>
    public ulong Winner { get; private set; } = ulong.MaxValue;
    /// <summary>True when the local player won the online match.</summary>
    public bool LocalWon => IsVersus && Winner != ulong.MaxValue && Winner == Net.LocalId;
    /// <summary>The local player was caught (online) and is watching the others.</summary>
    public bool LocalSpectating
    {
        get
        {
            PlayerController p = PlayerController.Instance;
            return IsPlaying && IsVersus && p != null && !p.Alive;
        }
    }

    /// <summary>The players the clown still hunts this round (alive, in the house).</summary>
    static IEnumerable<PlayerController> InHouse
    {
        get { foreach (PlayerController p in PlayerController.All) if (p != null && p.InHouse) yield return p; }
    }

    static int CountAlive()
    {
        int n = 0;
        foreach (PlayerController p in PlayerController.All) if (p != null && p.Alive) n++;
        return n;
    }

    // ------------------------------------------------------------------ Fight Back coin flip

    /// <summary>True while the coin is flipped after the clown found a player who holds a Fight Back card.</summary>
    public bool FightBackActive { get; private set; }
    public bool FightBackWon { get; private set; }
    /// <summary>The player who fights back.</summary>
    public ulong FightBackWho { get; private set; }
    /// <summary>True once the coin has landed and shows the result.</summary>
    public bool FightBackRevealed { get; private set; }
    /// <summary>0..1 progress of the flip.</summary>
    public float FightBackT { get; private set; }
    public float FightBackElapsed { get; private set; }
    /// <summary>How many half turns the coin makes. Even = it lands on the player's side.</summary>
    public int FightBackHalfTurns { get; private set; } = 10;
    public const float FightBackFlipTime = 2.4f;

    /// <summary>Host: flips the coin (result already decided) on every screen. Won = the clown runs away, lost = the player is caught.</summary>
    public void StartFightBack(PlayerController p, bool won, string winMessage, string loseMessage)
    {
        if (FightBackActive || !IsPlaying || p == null) return;
        FightBackActive = true; // at once: nothing else can happen until the coin lands
        if (MatchNet.Instance != null) MatchNet.Instance.FightBackRpc(p.OwnerClientId, won, winMessage, loseMessage);
        else PlayFightBack(p.OwnerClientId, won, winMessage, loseMessage);
    }

    /// <summary>Every screen: the coin flip. On the host the result is applied when it lands.</summary>
    public void PlayFightBack(ulong who, bool won, string winMessage, string loseMessage)
    {
        StartCoroutine(FightBackRoutine(who, won, winMessage, loseMessage));
    }

    System.Collections.IEnumerator FightBackRoutine(ulong who, bool won, string winMessage, string loseMessage)
    {
        FightBackActive = true;
        FightBackWho = who;
        FightBackWon = won;
        FightBackRevealed = false;
        FightBackT = 0f;
        FightBackElapsed = 0f;
        FightBackHalfTurns = won ? 10 : 11;
        AudioManager.Play(AudioManager.Sfx.DangerSting);

        int lastHalf = 0;
        while (FightBackElapsed < FightBackFlipTime)
        {
            FightBackElapsed += Time.deltaTime;
            FightBackT = Mathf.Clamp01(FightBackElapsed / FightBackFlipTime);
            float ease = 1f - Mathf.Pow(1f - FightBackT, 3f);
            int half = (int)(FightBackHalfTurns * ease);
            if (half != lastHalf)
            {
                lastHalf = half;
                AudioManager.Play(AudioManager.Sfx.Tick); // a click for every half turn
            }
            yield return null;
        }

        FightBackT = 1f;
        FightBackRevealed = true;
        AudioManager.Play(won ? AudioManager.Sfx.Key : AudioManager.Sfx.Denied);
        yield return new WaitForSeconds(1.5f);

        FightBackActive = false;
        if (!Net.IsServer) yield break; // the host decides what happens next
        PlayerController p = PlayerController.Find(who);
        if (won)
        {
            string msg = IsVersus && p != null ? p.DisplayName + " fought back! The clown ran away." : winMessage;
            SurviveRound(msg, false); // he is beaten and runs: no police scene
        }
        else if (p != null) PlayerCaught(p, loseMessage);
    }

    // ------------------------------------------------------------------ escape card

    /// <summary>True when an Escape card opened one of the escape doors (this round).</summary>
    public bool EscapeArmed { get; private set; }
    /// <summary>True while a player runs for the exit and the clown rushes them.</summary>
    public bool EscapeActive { get; private set; }
    /// <summary>The escape door that is open.</summary>
    public ExitDoor EscapeDoor { get; private set; }
    /// <summary>True during the short camera shot of the opened door, right before the clown spawns.</summary>
    public bool IsRevealing { get; private set; }
    /// <summary>Q works once a door is open and nobody is running for it.</summary>
    public bool CanUseEscape => IsPlaying && !IsPaused && EscapeArmed && !EscapeActive && !IsRevealing;
    /// <summary>The open door is only shown while the local player still holds the Escape card (or someone runs to it).</summary>
    public bool EscapeShown
    {
        get
        {
            if (!EscapeArmed || !IsPlaying) return false;
            if (EscapeActive) return true;
            PlayerController p = PlayerController.Instance;
            return p != null && p.CardCount(CardType.Escape) > 0;
        }
    }

    /// <summary>Host: opens one random escape door; players with an Escape card see it.</summary>
    bool ArmEscape(float focusSeconds)
    {
        if (!IsPlaying || EscapeArmed) return false;
        var doors = new List<ExitDoor>();
        foreach (ExitDoor d in ExitDoor.All) if (d.isEscapeDoor) doors.Add(d);
        if (doors.Count == 0) return false;
        EscapeDoor = doors[Random.Range(0, doors.Count)];
        EscapeArmed = true;
        int index = ExitDoor.All.IndexOf(EscapeDoor);
        if (MatchNet.Instance != null) MatchNet.Instance.EscapeDoorOpenedRpc(index, focusSeconds);
        return true;
    }

    /// <summary>Host: a player starts running for the open door: the clown rushes them.</summary>
    public bool ActivateEscape(PlayerController p)
    {
        if (p == null || !IsPlaying || !EscapeArmed || EscapeActive || !p.InHouse) return false;
        EscapeActive = true;
        if (KillerAI.Instance != null) KillerAI.Instance.BeginEscapeChase(p);
        NetFx.Toast("RUN! The clown is coming for you!", new Color(1f, 0.35f, 0.25f), 3f, p);
        if (IsVersus) foreach (PlayerController o in PlayerController.All)
            if (o != p) NetFx.Toast(p.DisplayName + " is running for the door!", new Color(1f, 0.6f, 0.3f), 3f, o);
        return true;
    }

    /// <summary>Host: a player reached the open door: they are outside and survive this round.</summary>
    public void EscapeSucceeded(PlayerController p)
    {
        if (!IsPlaying || roundEnding || p == null || !p.Alive) return;
        EscapeActive = false; // another Escape card holder may use the door now
        if (KillerAI.Instance != null) KillerAI.Instance.EndEscapeChase();
        NetFx.Play(AudioManager.Sfx.Win);
        PlayerGotAway(p, "You escaped through the door! You survive this round.");
    }

    /// <summary>Host: the car drove off with this player in it.</summary>
    public void CarDriverEscaped(PlayerController p)
    {
        if (!IsPlaying || roundEnding || p == null || !p.Alive) return;
        PlayerGotAway(p, "You drove away! You survive this round - but the car is gone.");
    }

    void PlayerGotAway(PlayerController p, string message)
    {
        p.ServerSetSafe(true);
        if (MatchNet.Instance != null) MatchNet.Instance.PlayerSafeRpc(p.OwnerClientId, message);
        // Nobody left in the house: the round is over without the police.
        if (!AnyInHouse()) SurviveRound(null, false);
    }

    static bool AnyInHouse()
    {
        foreach (PlayerController p in InHouse) return true;
        return false;
    }

    // ------------------------------------------------------------------ state

    /// <summary>Seconds left in the current phase.</summary>
    public float PhaseTimeLeft { get; private set; }
    public int Keys { get; private set; }
    public bool IsPaused { get; private set; }
    /// <summary>True when the simulation is frozen (pause in solo; online the game goes on behind the menu).</summary>
    public bool SimPaused => IsPaused && !NetSession.IsOnline;
    public string EndMessage { get; private set; } = "";

    public bool IsPlaying => State == GameState.Playing;
    /// <summary>True while the police scene plays at the end of a round. The players and the clown are frozen.</summary>
    public bool PoliceArriving { get; private set; }
    /// <summary>True when the local player may move and use action keys.</summary>
    public bool CanPlayerAct => IsPlaying && !IsPaused && !FightBackActive && !PoliceArriving && !roundEnding;
    /// <summary>True during the hiding phase of a round (the colored hints are shown then).</summary>
    public bool InHidingPhase => IsPlaying && CurrentPhase == Phase.Hiding && !PoliceArriving && !roundEnding;
    /// <summary>True from the moment everyone got away (door / car / Fight Back) until the next round starts.</summary>
    public bool RoundCleared { get; private set; }

    float hiddenFor;
    int lastTickSecond = -1;
    bool roundEnding;

    void Awake()
    {
        Instance = this;
        Time.timeScale = 1f;
        PhaseTimeLeft = hideTime;
        BestRounds = PlayerPrefs.GetInt(BestKey, 0);
        if (GetComponent<MenuScreens>() == null) gameObject.AddComponent<MenuScreens>();
    }

    System.Collections.IEnumerator Start()
    {
        // The cabinets (a backdrop on the menu; rebuilt with the same seed everywhere when a match starts).
        if (FindAnyObjectByType<SearchableSpawner>() == null) new GameObject("Searchables").AddComponent<SearchableSpawner>();
        MatchNet.SpawnIfNeeded(); // the host after "play again" (the scene was reloaded for everyone)

        if (!SkipMenu) yield break;
        SkipMenu = false;
        yield return null; // let every hiding spot claim its tile first
        if (Net.Active || NetSession.StartSolo()) StartGame();
    }

    /// <summary>Host: round 1 starts for every connected player.</summary>
    public void StartGame()
    {
        if (State != GameState.Menu || !Net.IsServer) return;
        State = GameState.Playing;
        Round = 1;
        Winner = ulong.MaxValue;
        NewRecord = false;
        roundEnding = false;
        MatchPlayers = Mathf.Max(1, PlayerController.All.Count);
        foreach (PlayerController p in PlayerController.All) p.ServerResetMatch();
        HidingSpot.ResetAll();
        CarEscape.Reset();
        if (KillerAI.Instance != null) KillerAI.Instance.ResetForRound();
        int seed = Random.Range(1, int.MaxValue);
        if (MatchNet.Instance != null) MatchNet.Instance.StartMatchRpc(seed, MatchPlayers);
        else SearchableSpawner.Rebuild(seed);
        BeginHidingPhase();
    }

    /// <summary>Other players: the host started the match.</summary>
    public void OnClientMatchStart(int players)
    {
        NetSession.Restarting = false;
        MatchPlayers = players;
        Winner = ulong.MaxValue;
        NewRecord = false;
        CarEscape.Reset();
        SearchableObject.ToastUntil = 0f;
    }

    void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb != null)
        {
            if (kb.escapeKey.wasPressedThisFrame && IsPlaying) TogglePause();
            // R restarts quickly from the solo game over screen.
            if (State == GameState.Lost && !IsVersus && kb.rKey.wasPressedThisFrame) PlayAgain();
        }

        if (IsPlaying && NetSession.Restarting && Net.IsServer) NetSession.Restarting = false;
        if (!Net.IsServer) return; // the rules run on the host
        if (IsPlaying && IsVersus && !roundEnding && !FightBackActive) CheckMatchEnd();

        if (!IsPlaying || SimPaused || IsRevealing || FightBackActive || PoliceArriving || roundEnding) return;
        if (CarEscape.Running) return; // the getaway plays out, the timers wait

        PhaseTimeLeft = Mathf.Max(0f, PhaseTimeLeft - Time.deltaTime);
        if (CurrentPhase == Phase.Hiding) UpdateHidingPhase();
        else if (PhaseTimeLeft <= 0f) SurviveRound("The police arrived. The clown ran away!", true);
    }

    // ------------------------------------------------------------------ caught / left / match end

    /// <summary>Host: the clown got this player. Solo: game over. Online: they watch the others from now on.</summary>
    public void PlayerCaught(PlayerController p, string reason)
    {
        if (!IsPlaying || p == null || !p.Alive) return;
        p.ServerSetCaught();
        if (!IsVersus)
        {
            Lose(reason);
            return;
        }
        if (MatchNet.Instance != null) MatchNet.Instance.CaughtRpc(p.OwnerClientId, reason);
        // The match end is checked next frame (two players can be caught at the same moment).
    }

    /// <summary>Every screen: a player was caught.</summary>
    public void OnPlayerCaught(ulong who, string reason)
    {
        if (!IsVersus) return;
        PlayerController p = PlayerController.Find(who);
        if (who == Net.LocalId)
        {
            AudioManager.Play(AudioManager.Sfx.Caught);
            SearchableObject.ShowToast(reason + "  You are out - watch the others (TAB to switch).", new Color(1f, 0.35f, 0.3f), 5f);
        }
        else
        {
            AudioManager.Play(AudioManager.Sfx.DangerSting);
            SearchableObject.ShowToast((p != null ? p.DisplayName : "A player") + " was caught!", new Color(1f, 0.45f, 0.35f), 3f);
        }
    }

    /// <summary>Host: a player left the game (closed it / lost the connection).</summary>
    public void OnPlayerLeft(PlayerController p)
    {
        HidingSpot.ReleaseAll(p);
        if (KillerAI.Instance != null && IsPlaying) KillerAI.Instance.EndEscapeChase();
    }

    /// <summary>Host: one player (or none) left alive = the match is over. Everyone else got away = the round ends quietly.</summary>
    void CheckMatchEnd()
    {
        int alive = CountAlive();
        if (alive <= 1)
        {
            ulong winner = ulong.MaxValue;
            foreach (PlayerController p in PlayerController.All) if (p != null && p.Alive) winner = p.OwnerClientId;
            EndMatch(winner);
            return;
        }
        if (!AnyInHouse() && !CarEscape.Running) SurviveRound(null, false);
    }

    void EndMatch(ulong winner)
    {
        State = GameState.Lost;
        Winner = winner;
        PlayerController w = PlayerController.Find(winner);
        EndMessage = w != null ? w.DisplayName + " is the last one alive!" : "The clown got everyone.";
        Debug.Log($"[Game] Match over after {RoundsSurvived} rounds: {EndMessage}");
        if (KillerAI.Instance != null) KillerAI.Instance.ResetForRound();
        StopAllCoroutines();
        PoliceArriving = false;
        RoundCleared = false;
        IsRevealing = false;
        SetQuietFade(false);
        NetFx.Play(AudioManager.Sfx.Win);
        ShowCursor();
    }

    // ------------------------------------------------------------------ end of a round

    /// <summary>
    /// The round is over. police = true: the police scene plays (time ran out).
    /// police = false: everyone got away on their own (door, car, Fight Back won): a short "round survived" fade instead.
    /// message = a line for every screen (null = none).
    /// </summary>
    public void SurviveRound(string message, bool police = true)
    {
        if (!IsPlaying || roundEnding || !Net.IsServer) return;
        roundEnding = true;
        if (!string.IsNullOrEmpty(message)) NetFx.Toast(message, new Color(0.45f, 0.75f, 1f), 4f);
        StartCoroutine(police ? RoundEndRoutine() : QuietRoundEnd());
    }

    System.Collections.IEnumerator QuietRoundEnd()
    {
        RoundCleared = true;
        if (KillerAI.Instance != null) KillerAI.Instance.ResetForRound(); // he is gone, no police needed
        yield return new WaitForSeconds(2.2f);
        SetQuietFade(true);
        yield return new WaitForSeconds(0.9f);
        if (!IsPlaying) { RoundCleared = false; SetQuietFade(false); yield break; }
        NextRound();
        RoundCleared = false;
        SetQuietFade(false);
    }

    /// <summary>The screen fades to black between rounds (on every screen, through the mirror).</summary>
    bool quietFade;
    void SetQuietFade(bool on)
    {
        if (quietFade == on) return;
        quietFade = on;
        MenuScreens.SetFade(on ? 1f : 0f);
    }

    System.Collections.IEnumerator RoundEndRoutine()
    {
        PoliceArrival police = PoliceArrival.Create();
        PoliceArriving = true;
        if (MatchNet.Instance != null) MatchNet.Instance.PoliceRpc(); // the scene plays on the other screens too
        yield return StartCoroutine(police.Run());
        PoliceArriving = false;
        if (police != null) Destroy(police.gameObject);
        if (!IsPlaying) yield break;
        NextRound();
    }

    void NextRound()
    {
        Round++;
        NetFx.Play(AudioManager.Sfx.AllKeys);
        if (KillerAI.Instance != null) KillerAI.Instance.ResetForRound();
        HidingSpot.ReleaseAll();
        foreach (PlayerController p in PlayerController.All) p.ServerSetSafe(false);
        SearchableSpawner.Refill(); // every cabinet can be searched again, with new contents
        if (MatchNet.Instance != null) MatchNet.Instance.NextRoundRpc(Round); // everyone comes out of hiding
        else if (PlayerController.Instance != null) PlayerController.Instance.ResetForRound();
        roundEnding = false;
        BeginHidingPhase();
    }

    void BeginHidingPhase()
    {
        CurrentPhase = Phase.Hiding;
        PhaseTimeLeft = hideTime;
        hiddenFor = 0f;
        lastTickSecond = -1;
        EscapeArmed = false;
        EscapeActive = false;
        EscapeDoor = null;
        IsRevealing = false;
        Debug.Log($"[Game] Round {Round}: hiding phase starts.");
        if (HidingSpot.CountUsable() == 0)
            NetFx.Toast("No hiding spots left... the clown is coming.", new Color(1f, 0.35f, 0.3f), 5f);
    }

    // ------------------------------------------------------------------ phases

    void UpdateHidingPhase()
    {
        // Everyone still in the house is hidden (the ones who got away do not count).
        bool anyone = false, allHidden = true;
        foreach (PlayerController p in InHouse)
        {
            anyone = true;
            if (!p.IsHidden) allHidden = false;
        }
        if (!anyone)
        {
            SurviveRound(null, false); // everybody drove off
            return;
        }
        hiddenFor = allHidden ? hiddenFor + Time.deltaTime : 0f;

        // Tick every second during the last 10 seconds.
        int second = Mathf.CeilToInt(PhaseTimeLeft);
        if (second > 0 && second <= 10 && second != lastTickSecond)
        {
            lastTickSecond = second;
            NetFx.Play(AudioManager.Sfx.Tick);
        }

        if (hiddenFor >= hiddenSettleTime || PhaseTimeLeft <= 0f) StartChasePhase();
    }

    void StartChasePhase()
    {
        // With an Escape card: first show the door that opened (camera + light), then the clown spawns.
        bool escapeCard = false;
        foreach (PlayerController p in InHouse) if (p.IsHidden && p.NetCard == CardType.Escape) escapeCard = true;
        if (!IsRevealing && !EscapeArmed && escapeCard && ArmEscape(2f))
        {
            StartCoroutine(RevealThenChase());
            return;
        }
        BeginChase();
    }

    System.Collections.IEnumerator RevealThenChase()
    {
        IsRevealing = true;
        yield return new WaitForSeconds(2f); // glide to the door, one second of looking at it
        IsRevealing = false;
        BeginChase();
    }

    void BeginChase()
    {
        CurrentPhase = Phase.Chase;
        PhaseTimeLeft = ChaseTimeThisRound;
        // Not hidden (and not just getting in) when the clown arrives = caught on the spot.
        var exposed = new List<PlayerController>();
        foreach (PlayerController p in InHouse)
            if (!p.IsHidden && !p.IsEnteringSpot && !p.IsEscaping) exposed.Add(p);
        Debug.Log($"[Game] Round {Round}: the killer arrives (search {ChaseTimeThisRound}s, exposed players: {exposed.Count}).");
        if (KillerAI.Instance != null) KillerAI.Instance.BeginHunt(exposed);
    }

    // ------------------------------------------------------------------ network mirror

    const ushort FEscapeArmed = 1, FEscapeActive = 2, FRevealing = 4, FPolice = 8, FRoundEnding = 16, FCleared = 32, FFade = 64;

    /// <summary>Host: the state the other players need.</summary>
    public void WriteNet(MatchNet net)
    {
        if (net.State.Value != (byte)State) net.State.Value = (byte)State;
        if (net.Phase.Value != (byte)CurrentPhase) net.Phase.Value = (byte)CurrentPhase;
        if (net.Round.Value != Round) net.Round.Value = Round;
        if (Mathf.Abs(net.PhaseTimeLeft.Value - PhaseTimeLeft) > 0.1f || (PhaseTimeLeft == 0f && net.PhaseTimeLeft.Value != 0f))
            net.PhaseTimeLeft.Value = PhaseTimeLeft;
        ushort f = 0;
        if (EscapeArmed) f |= FEscapeArmed;
        if (EscapeActive) f |= FEscapeActive;
        if (IsRevealing) f |= FRevealing;
        if (PoliceArriving) f |= FPolice;
        if (roundEnding) f |= FRoundEnding;
        if (RoundCleared) f |= FCleared;
        if (quietFade) f |= FFade;
        if (net.Flags.Value != f) net.Flags.Value = f;
        int door = EscapeDoor != null ? ExitDoor.All.IndexOf(EscapeDoor) : -1;
        if (net.EscapeDoor.Value != door) net.EscapeDoor.Value = door;
        if (net.MatchPlayers.Value != MatchPlayers) net.MatchPlayers.Value = MatchPlayers;
        if (net.Winner.Value != Winner) net.Winner.Value = Winner;
        if (net.EndMessage.Value.ToString() != EndMessage) net.EndMessage.Value = EndMessage ?? "";
    }

    /// <summary>Other players: copies the host's state.</summary>
    public void ReadNet(MatchNet net)
    {
        GameState before = State;
        State = (GameState)net.State.Value;
        CurrentPhase = (Phase)net.Phase.Value;
        Round = net.Round.Value;
        PhaseTimeLeft = net.PhaseTimeLeft.Value;
        ushort f = net.Flags.Value;
        EscapeArmed = (f & FEscapeArmed) != 0;
        EscapeActive = (f & FEscapeActive) != 0;
        IsRevealing = (f & FRevealing) != 0;
        PoliceArriving = (f & FPolice) != 0;
        roundEnding = (f & FRoundEnding) != 0;
        RoundCleared = (f & FCleared) != 0;
        SetQuietFade((f & FFade) != 0);
        int door = net.EscapeDoor.Value;
        EscapeDoor = door >= 0 && door < ExitDoor.All.Count ? ExitDoor.All[door] : null;
        MatchPlayers = net.MatchPlayers.Value;
        Winner = net.Winner.Value;
        EndMessage = net.EndMessage.Value.ToString();
        if (before == GameState.Playing && State == GameState.Lost) ShowCursor();
    }

    // ------------------------------------------------------------------ pause

    public void TogglePause() { SetPaused(!IsPaused); }

    /// <summary>Solo: freezes everything (timeScale 0). Online the game goes on behind the menu.</summary>
    public void SetPaused(bool paused)
    {
        if (!IsPlaying) return;
        IsPaused = paused;
        if (NetSession.IsOnline) return;
        Time.timeScale = paused ? 0f : 1f;
        AudioListener.pause = paused;
    }

    // ------------------------------------------------------------------ keys / end

    /// <summary>Called by a key when picked up (only used when useKeysAndExits is on).</summary>
    public void CollectKey()
    {
        if (!IsPlaying) return;
        Keys++;
        if (Keys == keysRequired) AudioManager.Play(AudioManager.Sfx.AllKeys); // exits are open
    }

    /// <summary>Solo game over.</summary>
    public void Lose(string reason)
    {
        if (!IsPlaying) return;
        State = GameState.Lost;
        EndMessage = reason;
        NewRecord = RoundsSurvived > BestRounds;
        if (NewRecord)
        {
            BestRounds = RoundsSurvived;
            PlayerPrefs.SetInt(BestKey, BestRounds);
            PlayerPrefs.Save();
        }
        AudioManager.Play(AudioManager.Sfx.Caught);
        IsPaused = false;
        AudioListener.pause = false;
        ShowCursor();
        // The game over screen slows time down to a stop (see MenuScreens).
        if (CameraFollow.Instance != null && KillerAI.Instance != null) CameraFollow.Instance.DeathShot(KillerAI.Instance.transform);
    }

    static void ShowCursor()
    {
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;
    }

    /// <summary>Old turn-based win through an exit: now it just survives the round.</summary>
    public void Win() { SurviveRound("You got out."); }

    /// <summary>Solo: a new game right away. Online: the host takes everyone back to the lobby.</summary>
    public void PlayAgain()
    {
        if (NetSession.IsOnline)
        {
            if (Net.IsServer) NetSession.ReloadForEveryone();
            return;
        }
        _ = NetSession.Leave(true, true);
    }

    /// <summary>Restart from the pause menu.</summary>
    public void Restart()
    {
        if (State == GameState.Menu) BackToMenu();
        else PlayAgain();
    }

    /// <summary>Leaves the game (online: the session) and goes back to the main menu.</summary>
    public void BackToMenu()
    {
        _ = NetSession.Leave();
    }

    /// <summary>Stops Play mode in the editor, quits the app in a build.</summary>
    public void Quit()
    {
        Time.timeScale = 1f;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }
}
