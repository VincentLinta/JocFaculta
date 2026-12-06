using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The shared state of a match, sent from the host to every player.
/// The rules (rounds, timers, the clown, hiding spots, cabinets, the car) only run on the host, in the usual classes.
/// Every frame the host copies their state in here and the other players copy it back out (a mirror),
/// so the HUD, the outlines and the clown look the same everywhere. One-off events (sounds, messages,
/// the police scene, the car leaving, the coin flip, a player being caught) are sent as RPCs.
/// Spawned by the host when the network starts; destroyed with the scene (play again respawns it).
/// </summary>
public class MatchNet : NetworkBehaviour
{
    public static MatchNet Instance { get; private set; }

    // ---- game
    public readonly NetworkVariable<byte> State = new NetworkVariable<byte>();
    public readonly NetworkVariable<byte> Phase = new NetworkVariable<byte>();
    public readonly NetworkVariable<int> Round = new NetworkVariable<int>(1);
    public readonly NetworkVariable<float> PhaseTimeLeft = new NetworkVariable<float>();
    public readonly NetworkVariable<ushort> Flags = new NetworkVariable<ushort>();
    public readonly NetworkVariable<int> EscapeDoor = new NetworkVariable<int>(-1);
    public readonly NetworkVariable<int> MatchPlayers = new NetworkVariable<int>(1);
    public readonly NetworkVariable<ulong> Winner = new NetworkVariable<ulong>(ulong.MaxValue);
    public readonly NetworkVariable<FixedString128Bytes> EndMessage = new NetworkVariable<FixedString128Bytes>();

    // ---- clown
    public readonly NetworkVariable<Vector3> KillerPos = new NetworkVariable<Vector3>(new Vector3(0f, -100f, 0f));
    public readonly NetworkVariable<float> KillerYaw = new NetworkVariable<float>();
    public readonly NetworkVariable<byte> KillerFlags = new NetworkVariable<byte>();
    public readonly NetworkVariable<byte> KillerState = new NetworkVariable<byte>();
    public readonly NetworkVariable<short> CheckingSpot = new NetworkVariable<short>(-1);
    public readonly NetworkVariable<float> CheckProgress = new NetworkVariable<float>();
    public readonly NetworkVariable<ulong> Witnessed = new NetworkVariable<ulong>(ulong.MaxValue);

    // ---- hiding spots (bit 0 checked, 1 occupied, 2 decoy) and cabinets (1 = searched)
    public NetworkList<byte> SpotFlags;
    public NetworkList<byte> Cabinets;

    // ---- car
    public readonly NetworkVariable<byte> CarFlags = new NetworkVariable<byte>();

    void Awake()
    {
        SpotFlags = new NetworkList<byte>();
        Cabinets = new NetworkList<byte>();
    }

    /// <summary>Host: spawns the match object once per scene.</summary>
    public static void SpawnIfNeeded()
    {
        if (!Net.Active || !Net.NM.IsServer || Instance != null) return;
        GameObject prefab = Resources.Load<GameObject>("Net/MatchNet");
        GameObject go = Instantiate(prefab);
        go.GetComponent<NetworkObject>().Spawn(true); // destroyed with the scene
    }

    public override void OnNetworkSpawn() { Instance = this; }

    public override void OnNetworkDespawn() { if (Instance == this) Instance = null; }

    void LateUpdate()
    {
        if (!IsSpawned) return;
        GameManager gm = GameManager.Instance;
        KillerAI killer = KillerAI.Instance;
        if (IsServer)
        {
            if (gm != null) gm.WriteNet(this);
            if (killer != null) killer.WriteNet(this);
            HidingSpot.WriteNet(this);
            SearchableObject.WriteNet(this);
            CarEscape.WriteNet(this);
        }
        else
        {
            if (gm != null) gm.ReadNet(this);
            if (killer != null) killer.ReadNet(this);
            HidingSpot.ReadNet(this);
            SearchableObject.ReadNet(this);
            CarEscape.ReadNet(this);
        }
    }

    // ================================================================== events (host -> everyone)

    /// <summary>A match starts: same house layout everywhere (seed), every player goes to his start tile.</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void StartMatchRpc(int seed, int players)
    {
        SearchableSpawner.Rebuild(seed);
        if (PlayerController.Instance != null) PlayerController.Instance.OnMatchStart();
        if (!IsServer && GameManager.Instance != null) GameManager.Instance.OnClientMatchStart(players);
    }

    /// <summary>A new round: every player comes out of his hiding spot (or back in after escaping).</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void NextRoundRpc(int round)
    {
        if (PlayerController.Instance != null) PlayerController.Instance.ResetForRound();
    }

    /// <summary>Play again: the screen stays black through the reload, straight into the new match.</summary>
    [Rpc(SendTo.NotServer)]
    public void RestartRpc()
    {
        NetSession.Restarting = true;
    }

    /// <summary>The police scene plays on the other players too (the host runs his own).</summary>
    [Rpc(SendTo.NotServer)]
    public void PoliceRpc()
    {
        PoliceArrival police = PoliceArrival.Create();
        StartCoroutine(RunPolice(police));
    }

    System.Collections.IEnumerator RunPolice(PoliceArrival police)
    {
        yield return police.Run();
        if (police != null) Destroy(police.gameObject);
    }

    [Rpc(SendTo.NotServer, Delivery = RpcDelivery.Unreliable)]
    public void SfxRpc(int sfx, Vector3 pos, bool positional)
    {
        if (positional) AudioManager.PlayAt((AudioManager.Sfx)sfx, pos);
        else AudioManager.Play((AudioManager.Sfx)sfx);
    }

    [Rpc(SendTo.ClientsAndHost)]
    public void ToastRpc(string text, Color color, float seconds, ulong onlyFor)
    {
        if (onlyFor != ulong.MaxValue && onlyFor != Net.LocalId) return;
        SearchableObject.ShowToast(text, color, seconds);
    }

    /// <summary>The escape door opened: players holding an Escape card see it.</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void EscapeDoorOpenedRpc(int door, float seconds)
    {
        PlayerController p = PlayerController.Instance;
        if (p == null || p.CardCount(CardType.Escape) == 0) return;
        ExitDoor d = door >= 0 && door < ExitDoor.All.Count ? ExitDoor.All[door] : null;
        if (d != null && CameraFollow.Instance != null) CameraFollow.Instance.FocusOn(d.transform, seconds);
        AudioManager.Play(AudioManager.Sfx.AllKeys);
        SearchableObject.ShowToast("ESCAPE - a door has opened! Press Q to run for it.", new Color(0.4f, 1f, 0.5f), 5f);
    }

    /// <summary>Both car items are in: the car drives away with this player in it.</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void CarRunRpc(ulong driver)
    {
        CarEscape.StartRun(PlayerController.Find(driver));
    }

    /// <summary>The coin flip of a Fight Back card, shown on every screen.</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void FightBackRpc(ulong who, bool won, string winMessage, string loseMessage)
    {
        if (GameManager.Instance != null) GameManager.Instance.PlayFightBack(who, won, winMessage, loseMessage);
    }

    /// <summary>A player was caught (online: he watches the others from now on).</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void CaughtRpc(ulong who, string reason)
    {
        if (GameManager.Instance != null) GameManager.Instance.OnPlayerCaught(who, reason);
    }

    /// <summary>A player got away for this round (escape door / car).</summary>
    [Rpc(SendTo.ClientsAndHost)]
    public void PlayerSafeRpc(ulong who, string message)
    {
        PlayerController p = PlayerController.Find(who);
        string name = p != null ? p.DisplayName : "A player";
        if (who == Net.LocalId) SearchableObject.ShowToast(message, new Color(0.45f, 0.75f, 1f), 4f);
        else SearchableObject.ShowToast(name + " got away this round!", new Color(0.45f, 0.75f, 1f), 3f);
    }
}

/// <summary>
/// Sounds and messages started by the rules on the host: played here and sent to the other players.
/// </summary>
public static class NetFx
{
    public static void Play(AudioManager.Sfx s)
    {
        AudioManager.Play(s);
        if (MatchNet.Instance != null && Net.Active && Net.NM.IsServer) MatchNet.Instance.SfxRpc((int)s, Vector3.zero, false);
    }

    public static void PlayAt(AudioManager.Sfx s, Vector3 pos)
    {
        AudioManager.PlayAt(s, pos);
        if (MatchNet.Instance != null && Net.Active && Net.NM.IsServer) MatchNet.Instance.SfxRpc((int)s, pos, true);
    }

    /// <summary>A message on every screen, or only on one player's screen.</summary>
    public static void Toast(string text, Color color, float seconds, PlayerController onlyFor = null)
    {
        ulong target = onlyFor != null ? onlyFor.OwnerClientId : ulong.MaxValue;
        if (MatchNet.Instance != null && Net.Active) MatchNet.Instance.ToastRpc(text, color, seconds, target);
        else SearchableObject.ShowToast(text, color, seconds);
    }
}
