using System;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Short helpers for "who runs the game here".</summary>
public static class Net
{
    public static NetworkManager NM => NetworkManager.Singleton;
    /// <summary>True while this game is hosting or connected (solo also runs as a local host).</summary>
    public static bool Active => NM != null && NM.IsListening;
    /// <summary>True on the host (and when no network runs at all, e.g. on the main menu): the game rules run here.</summary>
    public static bool IsServer => !Active || NM.IsServer;
    /// <summary>True on a joined player: the rules run on the host, this game only shows them.</summary>
    public static bool IsClientOnly => Active && !NM.IsServer;
    public static ulong LocalId => Active ? NM.LocalClientId : 0;
}

/// <summary>
/// Starts and stops the network. Created once and kept across scene reloads.
///   Solo:   a local host nobody can join (the same code path as online, with one player).
///   Host:   signs in anonymously, creates an online session (max 4 players) and gives a join code.
///   Join:   joins a session by its code.
/// The NetworkManager is built here in code, with the player prefab and the match prefab from Resources/Net.
/// </summary>
public class NetSession : MonoBehaviour
{
    public enum Mode { Offline, Solo, Online }

    public const int MaxPlayers = 4;
    public const string GameScene = "SampleScene";

    public static NetSession Instance { get; private set; }
    public static Mode CurrentMode { get; private set; } = Mode.Offline;
    public static bool IsOnline => CurrentMode == Mode.Online;
    /// <summary>True while signing in / creating / joining.</summary>
    public static bool Busy { get; private set; }
    /// <summary>Status line for the menu ("Connecting...", an error...).</summary>
    public static string Status { get; set; } = "";
    /// <summary>The join code of the online session (host and clients).</summary>
    public static string Code => session != null ? session.Code : "";

    static ISession session;
    static bool leaving;

    /// <summary>Creates the NetSession (and its NetworkManager) if it does not exist yet.</summary>
    public static NetSession Ensure()
    {
        if (Instance != null) return Instance;
        var go = new GameObject("NetSession");
        go.SetActive(false); // the NetworkManager reads its config in Awake: set it up first
        Instance = go.AddComponent<NetSession>();
        DontDestroyOnLoad(go);

        var nm = go.AddComponent<NetworkManager>();
        var utp = go.AddComponent<UnityTransport>();
        nm.NetworkConfig = new NetworkConfig { NetworkTransport = utp, EnableSceneManagement = true, ConnectionApproval = true };
        GameObject player = Resources.Load<GameObject>("Net/NetPlayer");
        GameObject match = Resources.Load<GameObject>("Net/MatchNet");
        nm.NetworkConfig.PlayerPrefab = player;
        nm.NetworkConfig.Prefabs.Add(new NetworkPrefab { Prefab = player });
        nm.NetworkConfig.Prefabs.Add(new NetworkPrefab { Prefab = match });
        go.SetActive(true);

        nm.ConnectionApprovalCallback = Approve;
        nm.OnServerStarted += OnServerStarted;
        nm.OnClientDisconnectCallback += OnClientDisconnect;
        return Instance;
    }

    // ------------------------------------------------------------------ host side

    /// <summary>Lets players in while the host is in the lobby, at most 4, never in the middle of a match.</summary>
    static void Approve(NetworkManager.ConnectionApprovalRequest req, NetworkManager.ConnectionApprovalResponse res)
    {
        res.CreatePlayerObject = true;
        res.Approved = true;
        if (req.ClientNetworkId == NetworkManager.ServerClientId) return; // the host himself
        GameManager gm = GameManager.Instance;
        if (Net.NM.ConnectedClientsIds.Count >= MaxPlayers) { res.Approved = false; res.Reason = "The game is full."; }
        else if (gm != null && gm.State == GameManager.GameState.Playing) { res.Approved = false; res.Reason = "The match has already started."; }
    }

    static void OnServerStarted()
    {
        // Joining players keep the scene they already have loaded (the same house) instead of reloading it.
        Net.NM.SceneManager.SetClientSynchronizationMode(LoadSceneMode.Additive);
        MatchNet.SpawnIfNeeded();
    }

    // ------------------------------------------------------------------ start

    /// <summary>One player on a local host (nobody can join).</summary>
    public static bool StartSolo()
    {
        Ensure();
        var utp = Net.NM.GetComponent<UnityTransport>();
        for (ushort port = 7777; port < 7800; port++)
        {
            utp.SetConnectionData("127.0.0.1", port, "127.0.0.1");
            if (Net.NM.StartHost()) { CurrentMode = Mode.Solo; return true; }
        }
        Status = "Could not start the game.";
        return false;
    }

    /// <summary>Creates an online session; players join with the code.</summary>
    public static async Task<bool> HostOnline()
    {
        if (Busy) return false;
        Ensure();
        Busy = true;
        Status = "Creating the game...";
        try
        {
            await SignIn();
            var options = new SessionOptions { MaxPlayers = MaxPlayers, IsPrivate = false }.WithRelayNetwork();
            session = await MultiplayerService.Instance.CreateSessionAsync(options);
            CurrentMode = Mode.Online;
            HookSession();
            Status = "";
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Net] Host failed: " + e);
            Status = "Could not create the game: " + Short(e);
            await CleanUp();
            return false;
        }
        finally { Busy = false; }
    }

    /// <summary>Joins an online session by its code.</summary>
    public static async Task<bool> JoinOnline(string code)
    {
        if (Busy) return false;
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length == 0) { Status = "Type the code first."; return false; }
        Ensure();
        Busy = true;
        Status = "Joining " + code + "...";
        try
        {
            await SignIn();
            session = await MultiplayerService.Instance.JoinSessionByCodeAsync(code);
            CurrentMode = Mode.Online;
            HookSession();
            Status = "";
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Net] Join failed: " + e);
            Status = "Could not join: " + Short(e);
            await CleanUp();
            return false;
        }
        finally { Busy = false; }
    }

    static async Task SignIn()
    {
        if (UnityServices.State != ServicesInitializationState.Initialized)
        {
            // A fresh anonymous profile for every running copy of the game, so two copies on one PC are two players.
            var options = new InitializationOptions();
            options.SetProfile("p" + System.Diagnostics.Process.GetCurrentProcess().Id);
            await UnityServices.InitializeAsync(options);
        }
        if (!AuthenticationService.Instance.IsSignedIn)
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
    }

    static void HookSession()
    {
        if (session == null) return;
        session.RemovedFromSession += () => { if (!leaving) Disconnected("You were removed from the game."); };
        session.Deleted += () => { if (!leaving) Disconnected("The host closed the game."); };
    }

    static string Short(Exception e)
    {
        string m = e is SessionException se ? se.Error.ToString() : e.Message;
        if (string.IsNullOrEmpty(m)) m = e.GetType().Name;
        return m.Length > 90 ? m.Substring(0, 90) + "..." : m;
    }

    // ------------------------------------------------------------------ stop

    static void OnClientDisconnect(ulong clientId)
    {
        if (Net.NM == null) return;
        // The local player lost the connection (host left, kicked, game full / started).
        if (!Net.NM.IsServer && clientId == Net.NM.LocalClientId && !leaving)
        {
            string reason = Net.NM.DisconnectReason;
            Disconnected(string.IsNullOrEmpty(reason) ? "Lost the connection to the host." : reason);
        }
    }

    static async void Disconnected(string reason)
    {
        Status = reason;
        await Leave(false);
    }

    /// <summary>Leaves the game (session + network) and goes back to the main menu (skipMenu: straight into a new solo game).</summary>
    public static async Task Leave(bool clearStatus = true, bool skipMenu = false)
    {
        if (leaving) return;
        if (clearStatus) Status = "";
        await CleanUp();
        Restarting = false;
        GameManager.SkipMenu = skipMenu;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        if (Application.isPlaying) SceneManager.LoadScene(GameScene); // in the Editor play mode can stop before the leave finishes
    }

    static async Task CleanUp()
    {
        leaving = true;
        try
        {
            ISession s = session;
            session = null;
            if (s != null)
            {
                try { await s.LeaveAsync(); } catch (Exception e) { Debug.LogWarning("[Net] Leave: " + e.Message); }
            }
            if (Net.NM != null && Net.NM.IsListening) Net.NM.Shutdown();
            // Wait for the shutdown to finish before anything starts again.
            for (int i = 0; i < 100 && Net.NM != null && Net.NM.ShutdownInProgress; i++) await Task.Yield();
        }
        finally
        {
            CurrentMode = Mode.Offline;
            leaving = false;
        }
    }

    /// <summary>
    /// True from "play again" until the new match starts: the screen stays black instead of showing the lobby.
    /// Set on every computer (MatchNet.RestartRpc); kept across the scene reload.
    /// </summary>
    public static bool Restarting;

    /// <summary>Host only: reloads the house for everyone and starts a new match with the players still here.</summary>
    public static void ReloadForEveryone()
    {
        if (!Net.Active || !Net.NM.IsServer) return;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        if (MatchNet.Instance != null) MatchNet.Instance.RestartRpc();
        Restarting = true;
        Net.NM.SceneManager.OnLoadEventCompleted -= OnReloaded;
        Net.NM.SceneManager.OnLoadEventCompleted += OnReloaded;
        Net.NM.SceneManager.LoadScene(GameScene, LoadSceneMode.Single);
    }

    /// <summary>Host: every player has the new house loaded: the match starts.</summary>
    static void OnReloaded(string scene, LoadSceneMode mode, System.Collections.Generic.List<ulong> done, System.Collections.Generic.List<ulong> timedOut)
    {
        Net.NM.SceneManager.OnLoadEventCompleted -= OnReloaded;
        if (Instance != null) Instance.StartCoroutine(StartAfterReload());
    }

    static System.Collections.IEnumerator StartAfterReload()
    {
        yield return null; // let the new scene finish its Start (hiding spots claim their tiles, MatchNet spawns)
        yield return null;
        GameManager gm = GameManager.Instance;
        if (gm != null && Net.Active && Net.NM.IsServer) gm.StartGame();
        if (gm == null || !gm.IsPlaying) Restarting = false;
    }

    void OnApplicationQuit()
    {
        leaving = true;
        if (session != null) { try { session.LeaveAsync(); } catch { } }
    }
}
