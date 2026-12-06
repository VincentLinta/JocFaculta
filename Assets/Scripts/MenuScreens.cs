using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// The main menu and the game over screen, built at runtime (uGUI). Added automatically by the GameManager object.
/// Main menu: the house orbits slowly behind a dark, blurred overlay; big glowing title, animated buttons, embers.
/// Game over: red flash, time slows to a stop on the clown, then "YOU DIED" with the rounds survived and the best score.
/// Online: HOST ONLINE gives a join code, JOIN ONLINE takes one; the lobby lists the players until the host starts.
/// The online match ends with the last player alive.
/// </summary>
public class MenuScreens : MonoBehaviour
{
    static readonly Color Bone = new Color(0.93f, 0.9f, 0.84f);
    static readonly Color Blood = new Color(0.86f, 0.08f, 0.06f);
    static readonly Color DeepRed = new Color(0.35f, 0.02f, 0.02f);
    static readonly Color Gold = new Color(1f, 0.78f, 0.25f);

    Font titleFont, bodyFont;
    RectTransform root;
    Canvas canvas;

    // main menu
    CanvasGroup menuGroup;
    RectTransform titleRT;
    Text title, titleGlow, subtitle, bestText;
    readonly List<MenuButton> menuButtons = new List<MenuButton>();
    CanvasGroup howGroup;
    readonly List<Ember> embers = new List<Ember>();
    RectTransform emberLayer;
    Image fade;
    float fadeTarget, fadeAlpha = 1f;
    static MenuScreens instance;

    /// <summary>Fades the whole screen to black (1) or back (0), e.g. between rounds.</summary>
    public static void SetFade(float target)
    {
        if (instance != null && !instance.starting) instance.fadeTarget = target;
    }
    bool starting;

    // game over
    CanvasGroup overGroup;
    Image overFlash;
    Text overTitle, overTitleGlow, overReason, overRounds, overBest, overRecord;
    RectTransform overPanel;
    readonly List<MenuButton> overButtons = new List<MenuButton>();
    float overTime = -1f;
    Text overHint, overRoundsLabel;

    Image noise;
    Sprite roundSprite, softSprite, gradientSprite, splatterSprite, noiseSprite, glowSprite;

    class MenuButton
    {
        public RectTransform rt;
        public Image bg, accent;
        public Text label;
        public float hover, appear;
        public Vector2 basePos;
        public bool over;
    }

    class Ember
    {
        public RectTransform rt;
        public Image img;
        public float speed, sway, phase, life, maxLife;
    }

    void Awake() { instance = this; }

    void Start()
    {
        titleFont = Font.CreateDynamicFontFromOSFont(new[] { "Impact", "Haettenschweiler", "Arial Black", "Arial" }, 64);
        bodyFont = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI Semibold", "Segoe UI", "Arial" }, 32);
        Font fallback = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (titleFont == null) titleFont = fallback;
        if (bodyFont == null) bodyFont = fallback;

        roundSprite = MakeRoundedSprite(64, 18);
        softSprite = MakeSoftSprite(64);
        gradientSprite = MakeGradientSprite();
        splatterSprite = MakeSplatterSprite(256);
        noiseSprite = MakeNoiseSprite(128);
        glowSprite = MakeGlowSprite(128);

        if (EventSystem.current == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule)).transform.SetParent(transform, false);

        var go = new GameObject("MenuScreens", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        go.transform.SetParent(transform, false);
        canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        root = (RectTransform)go.transform;

        BuildMenu();
        BuildHowToPlay();
        BuildGameOver();

        noise = Img("Grain", root, new Color(1f, 1f, 1f, 0.035f), noiseSprite);
        Stretch(noise.rectTransform);
        // Bigger than the screen: it jitters by up to 60 px (see Update) and must never uncover an edge.
        noise.rectTransform.offsetMin = new Vector2(-80f, -80f);
        noise.rectTransform.offsetMax = new Vector2(80f, 80f);
        noise.type = Image.Type.Tiled;

        fade = Img("Fade", root, Color.black, null);
        Stretch(fade.rectTransform);
        fadeAlpha = 1f;
        fadeTarget = 0f;
    }

    // ================================================================== build: main menu

    void BuildMenu()
    {
        var g = new GameObject("MainMenu", typeof(RectTransform), typeof(CanvasGroup));
        g.transform.SetParent(root, false);
        Stretch((RectTransform)g.transform);
        menuGroup = g.GetComponent<CanvasGroup>();
        RectTransform m = (RectTransform)g.transform;

        // Dark gradient from the left (the house stays visible on the right) + vignette + red mist at the bottom.
        Image grad = Img("Gradient", m, Color.white, gradientSprite);
        Stretch(grad.rectTransform);
        Image vig = Img("Vignette", m, new Color(0f, 0f, 0f, 0.85f), MakeVignette());
        Stretch(vig.rectTransform);
        Image mist = Img("RedMist", m, new Color(0.6f, 0.02f, 0.02f, 0.35f), softSprite);
        Place(mist.rectTransform, new Vector2(0.5f, 0f), new Vector2(0f, -260f), new Vector2(2600f, 620f));

        emberLayer = new GameObject("Embers", typeof(RectTransform)).GetComponent<RectTransform>();
        emberLayer.SetParent(m, false);
        Stretch(emberLayer);
        for (int i = 0; i < 46; i++) embers.Add(NewEmber(true));

        // Title block (left).
        Image halo = Img("TitleHalo", m, new Color(0.9f, 0.05f, 0.03f, 0.28f), glowSprite);
        Place(halo.rectTransform, new Vector2(0f, 1f), new Vector2(40f, -60f), new Vector2(1150f, 520f));

        titleGlow = Txt("TitleGlow", m, "MURDER\nSEEK", titleFont, 210, TextAnchor.UpperLeft, new Color(1f, 0.1f, 0.05f, 0.5f));
        Place(titleGlow.rectTransform, new Vector2(0f, 1f), new Vector2(130f, -110f), new Vector2(1100f, 480f));
        titleGlow.lineSpacing = 0.82f;
        AddShadow(titleGlow, new Color(1f, 0f, 0f, 0.6f), new Vector2(0f, 0f), 6);

        title = Txt("Title", m, "MURDER\nSEEK", titleFont, 210, TextAnchor.UpperLeft, Bone);
        titleRT = title.rectTransform;
        Place(titleRT, new Vector2(0f, 1f), new Vector2(130f, -110f), new Vector2(1100f, 480f));
        title.lineSpacing = 0.82f;
        var sh = title.gameObject.AddComponent<Shadow>();
        sh.effectColor = new Color(0.4f, 0f, 0f, 0.9f);
        sh.effectDistance = new Vector2(6f, -6f);

        Image bar = Img("TitleBar", m, Blood, null);
        Place(bar.rectTransform, new Vector2(0f, 1f), new Vector2(136f, -560f), new Vector2(420f, 6f));

        subtitle = Txt("Subtitle", m, "H I D E .    S U R V I V E .    D O N ' T   G E T   F O U N D .", bodyFont, 26, TextAnchor.UpperLeft, new Color(0.85f, 0.8f, 0.75f, 0.85f));
        Place(subtitle.rectTransform, new Vector2(0f, 1f), new Vector2(136f, -585f), new Vector2(1200f, 40f));

        // Buttons.
        string[] labels = { "PLAY SOLO", "HOST ONLINE", "JOIN ONLINE", "HOW TO PLAY", "QUIT" };
        mainButtons = new GameObject("Buttons", typeof(RectTransform)).GetComponent<RectTransform>();
        mainButtons.SetParent(m, false);
        Stretch(mainButtons);
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            MenuButton b = MakeMenuButton(mainButtons, labels[i], new Vector2(136f, -650f - i * 84f), new Vector2(460f, 70f), () => OnMenuButton(idx));
            menuButtons.Add(b);
        }

        BuildNameField(mainButtons);

        statusText = Txt("Status", m, "", bodyFont, 26, TextAnchor.UpperLeft, new Color(1f, 0.75f, 0.45f));
        Place(statusText.rectTransform, new Vector2(0f, 1f), new Vector2(620f, -820f), new Vector2(900f, 120f));
        statusText.horizontalOverflow = HorizontalWrapMode.Wrap;

        BuildJoin(m);
        BuildLobby(m);

        bestText = Txt("Best", m, "", bodyFont, 30, TextAnchor.LowerRight, Gold);
        Place(bestText.rectTransform, new Vector2(1f, 0f), new Vector2(-70f, 60f), new Vector2(800f, 50f));
        Text ver = Txt("Version", m, "survive as many rounds as you can", bodyFont, 20, TextAnchor.LowerRight, new Color(1f, 1f, 1f, 0.35f));
        Place(ver.rectTransform, new Vector2(1f, 0f), new Vector2(-70f, 30f), new Vector2(800f, 30f));
    }

    // ================================================================== build: join + lobby (online)

    RectTransform mainButtons;
    Text statusText;
    RectTransform joinPanel;
    InputField codeInput;
    readonly List<MenuButton> joinButtons = new List<MenuButton>();
    bool joinOpen;

    RectTransform lobbyPanel;
    Text lobbyCode, lobbyPlayers, lobbyHint;
    MenuButton lobbyStart;
    readonly List<MenuButton> lobbyButtons = new List<MenuButton>();

    InputField nameInput;

    /// <summary>"YOUR NAME" box: the name the other players see online (saved on this computer).</summary>
    void BuildNameField(RectTransform parent)
    {
        Text label = Txt("NameLabel", parent, "YOUR NAME", bodyFont, 24, TextAnchor.LowerLeft, new Color(0.9f, 0.85f, 0.8f, 0.8f));
        Place(label.rectTransform, new Vector2(0f, 1f), new Vector2(624f, -700f), new Vector2(420f, 36f));

        Image box = Img("NameBox", parent, new Color(0.08f, 0.03f, 0.03f, 0.85f), roundSprite);
        box.type = Image.Type.Sliced;
        box.raycastTarget = true;
        Place(box.rectTransform, new Vector2(0f, 1f), new Vector2(620f, -734f), new Vector2(420f, 66f));
        Text input = Txt("Text", box.rectTransform, "", bodyFont, 32, TextAnchor.MiddleLeft, Bone);
        Stretch(input.rectTransform);
        input.rectTransform.offsetMin = new Vector2(22f, 0f);
        input.rectTransform.offsetMax = new Vector2(-22f, 0f);
        input.supportRichText = false;
        Text placeholder = Txt("Placeholder", box.rectTransform, "Player", bodyFont, 30, TextAnchor.MiddleLeft, new Color(1f, 1f, 1f, 0.3f));
        Stretch(placeholder.rectTransform);
        placeholder.rectTransform.offsetMin = new Vector2(22f, 0f);
        nameInput = box.gameObject.AddComponent<InputField>();
        nameInput.textComponent = input;
        nameInput.placeholder = placeholder;
        nameInput.characterLimit = PlayerController.MaxNameLength;
        nameInput.onValidateInput = (text, index, c) => c == '<' || c == '>' || char.IsControl(c) ? '\0' : c;
        nameInput.text = PlayerController.SavedName;
        nameInput.onValueChanged.AddListener(v => PlayerController.SavedName = v);
    }

    void BuildJoin(RectTransform m)
    {
        joinPanel = new GameObject("Join", typeof(RectTransform)).GetComponent<RectTransform>();
        joinPanel.SetParent(m, false);
        Stretch(joinPanel);

        Text label = Txt("Label", joinPanel, "JOIN CODE", titleFont, 44, TextAnchor.MiddleLeft, Bone);
        Place(label.rectTransform, new Vector2(0f, 1f), new Vector2(136f, -650f), new Vector2(460f, 60f));

        Image box = Img("CodeBox", joinPanel, new Color(0.08f, 0.03f, 0.03f, 0.9f), roundSprite);
        box.type = Image.Type.Sliced;
        box.raycastTarget = true;
        Place(box.rectTransform, new Vector2(0f, 1f), new Vector2(136f, -720f), new Vector2(460f, 78f));
        Text input = Txt("Text", box.rectTransform, "", titleFont, 46, TextAnchor.MiddleCenter, Bone);
        Stretch(input.rectTransform);
        input.supportRichText = false;
        Text placeholder = Txt("Placeholder", box.rectTransform, "type the code", bodyFont, 28, TextAnchor.MiddleCenter, new Color(1f, 1f, 1f, 0.3f));
        Stretch(placeholder.rectTransform);
        codeInput = box.gameObject.AddComponent<InputField>();
        codeInput.textComponent = input;
        codeInput.placeholder = placeholder;
        codeInput.characterLimit = 12;
        codeInput.onValidateInput = (text, index, c) => char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '\0';

        joinButtons.Add(MakeMenuButton(joinPanel, "JOIN", new Vector2(136f, -820f), new Vector2(220f, 70f), () => DoJoin()));
        joinButtons.Add(MakeMenuButton(joinPanel, "BACK", new Vector2(376f, -820f), new Vector2(220f, 70f), () => ShowJoin(false)));
        joinPanel.gameObject.SetActive(false);
    }

    void BuildLobby(RectTransform m)
    {
        lobbyPanel = new GameObject("Lobby", typeof(RectTransform)).GetComponent<RectTransform>();
        lobbyPanel.SetParent(m, false);
        Stretch(lobbyPanel);

        Image card = Img("Card", lobbyPanel, new Color(0.07f, 0.03f, 0.03f, 0.9f), roundSprite);
        card.type = Image.Type.Sliced;
        Place(card.rectTransform, new Vector2(0f, 1f), new Vector2(116f, -620f), new Vector2(900f, 440f));
        RectTransform c = card.rectTransform;

        Text t = Txt("Title", c, "LOBBY", titleFont, 54, TextAnchor.UpperLeft, Bone);
        Place(t.rectTransform, new Vector2(0f, 1f), new Vector2(30f, -18f), new Vector2(400f, 70f));
        lobbyCode = Txt("Code", c, "", titleFont, 54, TextAnchor.UpperRight, Gold);
        Place(lobbyCode.rectTransform, new Vector2(1f, 1f), new Vector2(-170f, -18f), new Vector2(560f, 70f));
        lobbyCode.rectTransform.pivot = new Vector2(1f, 1f);
        lobbyCode.rectTransform.anchoredPosition = new Vector2(-170f, -18f);

        MenuButton copy = MakeMenuButton(c, "COPY", Vector2.zero, new Vector2(130f, 56f), CopyCode);
        copy.rt.anchorMin = copy.rt.anchorMax = copy.rt.pivot = new Vector2(1f, 1f);
        copy.basePos = new Vector2(-30f, -22f);
        copy.rt.anchoredPosition = copy.basePos;
        copy.label.fontSize = 30;
        copy.label.rectTransform.offsetMin = new Vector2(24f, 0f);
        lobbyButtons.Add(copy);

        lobbyPlayers = Txt("Players", c, "", bodyFont, 32, TextAnchor.UpperLeft, Bone);
        Place(lobbyPlayers.rectTransform, new Vector2(0f, 1f), new Vector2(34f, -100f), new Vector2(840f, 190f));
        lobbyPlayers.lineSpacing = 1.15f;
        lobbyHint = Txt("Hint", c, "", bodyFont, 22, TextAnchor.UpperLeft, new Color(1f, 1f, 1f, 0.5f));
        Place(lobbyHint.rectTransform, new Vector2(0f, 1f), new Vector2(34f, -290f), new Vector2(840f, 40f));

        lobbyStart = MakeMenuButton(c, "START", new Vector2(30f, -340f), new Vector2(300f, 74f), StartOnline);
        lobbyButtons.Add(lobbyStart);
        lobbyButtons.Add(MakeMenuButton(c, "LEAVE", new Vector2(350f, -340f), new Vector2(300f, 74f), () => { _ = NetSession.Leave(); }));
        lobbyPanel.gameObject.SetActive(false);
    }

    void ShowJoin(bool on)
    {
        joinOpen = on;
        AudioManager.Play(AudioManager.Sfx.Tick);
        if (on)
        {
            NetSession.Status = "";
            codeInput.text = "";
            codeInput.Select();
            codeInput.ActivateInputField();
        }
    }

    async void DoJoin()
    {
        if (NetSession.Busy) return;
        AudioManager.Play(AudioManager.Sfx.Key);
        if (await NetSession.JoinOnline(codeInput.text)) joinOpen = false;
    }

    async void DoHost()
    {
        if (NetSession.Busy) return;
        await NetSession.HostOnline();
    }

    void CopyCode()
    {
        GUIUtility.systemCopyBuffer = NetSession.Code;
        AudioManager.Play(AudioManager.Sfx.Key);
        NetSession.Status = "Code copied - send it to your friends.";
    }

    void StartOnline()
    {
        if (starting || !Net.Active || !Net.NM.IsServer) return;
        AudioManager.Play(AudioManager.Sfx.Key);
        NetSession.Status = "";
        starting = true;
        fadeTarget = 1f;
    }

    /// <summary>Main menu, join box or lobby: only one of them shows.</summary>
    void UpdateOnline(float dt, float appear)
    {
        bool lobby = Net.Active && NetSession.IsOnline;
        bool join = !lobby && joinOpen;
        bool main = !lobby && !join;
        if (mainButtons.gameObject.activeSelf != main) mainButtons.gameObject.SetActive(main);
        if (joinPanel.gameObject.activeSelf != join) joinPanel.gameObject.SetActive(join);
        if (lobbyPanel.gameObject.activeSelf != lobby) lobbyPanel.gameObject.SetActive(lobby);

        statusText.text = NetSession.Status;
        statusText.rectTransform.anchoredPosition = lobby ? new Vector2(136f, -1075f) : new Vector2(620f, -820f);

        if (join) for (int i = 0; i < joinButtons.Count; i++) UpdateButton(joinButtons[i], dt, appear);
        if (!lobby) return;

        bool host = Net.NM.IsServer;
        lobbyCode.text = "CODE  " + NetSession.Code;
        var sb = new System.Text.StringBuilder();
        var players = new List<PlayerController>(PlayerController.All);
        players.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        foreach (PlayerController p in players)
        {
            sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(p.SlotColor)).Append(">\u25CF</color>  ").Append(p.DisplayName);
            if (p.OwnerClientId == Unity.Netcode.NetworkManager.ServerClientId) sb.Append("  <size=22><color=#FFC740>HOST</color></size>");
            if (p == PlayerController.Instance) sb.Append("  <size=22>(you)</size>");
            sb.Append('\n');
        }
        for (int i = players.Count; i < NetSession.MaxPlayers; i++) sb.Append("<color=#FFFFFF44>\u25CB  waiting for a player...</color>\n");
        lobbyPlayers.text = sb.ToString();
        lobbyHint.text = host ? (players.Count < 2 ? "Send the code to your friends (2-4 players). You can also start alone." : "Everyone in? Press START.")
                              : "Waiting for the host to start the game...";
        if (lobbyStart.bg.gameObject.activeSelf != host) lobbyStart.bg.gameObject.SetActive(host);
        for (int i = 0; i < lobbyButtons.Count; i++) UpdateButton(lobbyButtons[i], dt, appear);
    }

    void BuildHowToPlay()
    {
        var g = new GameObject("HowToPlay", typeof(RectTransform), typeof(CanvasGroup));
        g.transform.SetParent(root, false);
        Stretch((RectTransform)g.transform);
        howGroup = g.GetComponent<CanvasGroup>();
        RectTransform h = (RectTransform)g.transform;

        Image dim = Img("Dim", h, new Color(0f, 0f, 0f, 0.7f), null);
        Stretch(dim.rectTransform);
        dim.raycastTarget = true;

        Image card = Img("Card", h, new Color(0.07f, 0.04f, 0.04f, 0.96f), roundSprite);
        card.type = Image.Type.Sliced;
        Place(card.rectTransform, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1240f, 960f));
        Image edge = Img("Edge", card.rectTransform, Blood, null);
        Place(edge.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -2f), new Vector2(1180f, 4f));

        Text t = Txt("Title", card.rectTransform, "HOW TO PLAY", titleFont, 80, TextAnchor.UpperCenter, Bone);
        Place(t.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -30f), new Vector2(1100f, 100f));

        string body =
            "<b><color=#FF5544>THE RULES</color></b>\n" +
            "Every round you get <b>60 seconds</b> to hide. If you are not hidden when the clown arrives, you die.\n" +
            "He searches the spots one by one: <b>30 s</b> in round 1, <b>+10 s</b> every round. Then the police come and he runs.\n" +
            "Spots he searched stay <color=#FF4433>red</color> forever - you can not hide there again. Once hidden, you can not get out.\n\n" +
            "<b><color=#FF5544>HINTS (only while hiding)</color></b>\n" +
            "<color=#66FF77>Green</color> = free hiding spot     <color=#4499FF>Blue</color> = cabinet to search     <color=#FF4433>Red</color> = already searched\n\n" +
            "<b><color=#FF5544>CARDS (one at a time)</color></b>\n" +
            "<color=#73CCFF>FORTIFY</color> he searches your spot 2.5x slower     <color=#FFA640>ESCAPE</color> Q: run out the open door, survive the round\n" +
            "<color=#FF6666>FIGHT BACK</color> 50% to beat him when he finds you     <color=#BFF273>DECOY</color> F: send him to an unchecked spot\n" +
            "<color=#FFFA99>FLASHBANG</color> G: blind him, run to another spot     <color=#BFD9FF>CAR KEY + REMOTE</color> drive away once\n\n" +
            "<b><color=#FF5544>ONLINE (2-4 PLAYERS)</color></b>\n" +
            "HOST ONLINE gives you a code; friends type it in JOIN ONLINE. Caught players watch the rest. <b>Last one alive wins.</b>\n\n" +
            "<b><color=#FF5544>CONTROLS</color></b>\n" +
            "Click: walk    Space / Shift: run    E: hide / search    Right mouse: rotate    Wheel: zoom    Esc: pause";
        Text b = Txt("Body", card.rectTransform, body, bodyFont, 25, TextAnchor.UpperLeft, new Color(0.9f, 0.87f, 0.82f));
        b.supportRichText = true;
        b.horizontalOverflow = HorizontalWrapMode.Wrap;
        b.lineSpacing = 1.12f;
        Place(b.rectTransform, new Vector2(0.5f, 1f), new Vector2(0f, -140f), new Vector2(1120f, 680f));
        // Always fits above the BACK button: the text shrinks a little instead of running under it.
        b.verticalOverflow = VerticalWrapMode.Truncate;
        b.resizeTextForBestFit = true;
        b.resizeTextMinSize = 16;
        b.resizeTextMaxSize = 25;

        MenuButton back = MakeMenuButton(card.rectTransform, "BACK", new Vector2(0f, 0f), new Vector2(320f, 70f), () => ShowHow(false));
        back.rt.anchorMin = back.rt.anchorMax = back.rt.pivot = new Vector2(0.5f, 0f);
        back.basePos = new Vector2(0f, 32f);
        back.rt.anchoredPosition = back.basePos;
        menuButtons.Add(back);

        howGroup.alpha = 0f;
        howGroup.blocksRaycasts = false;
        g.SetActive(false);
    }

    // ================================================================== build: game over

    void BuildGameOver()
    {
        var g = new GameObject("GameOver", typeof(RectTransform), typeof(CanvasGroup));
        g.transform.SetParent(root, false);
        Stretch((RectTransform)g.transform);
        overGroup = g.GetComponent<CanvasGroup>();
        RectTransform o = (RectTransform)g.transform;

        overFlash = Img("Flash", o, new Color(0.8f, 0f, 0f, 0f), null);
        Stretch(overFlash.rectTransform);

        Image dim = Img("Dim", o, new Color(0f, 0f, 0f, 0.72f), MakeVignette());
        Stretch(dim.rectTransform);
        dim.raycastTarget = true;
        Image dark = Img("Dark", o, new Color(0.05f, 0f, 0f, 0.55f), null);
        Stretch(dark.rectTransform);

        overPanel = new GameObject("Panel", typeof(RectTransform)).GetComponent<RectTransform>();
        overPanel.SetParent(o, false);
        Place(overPanel, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1400f, 900f));

        Image splat = Img("Splatter", overPanel, new Color(0.55f, 0.02f, 0.02f, 0.85f), splatterSprite);
        Place(splat.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 190f), new Vector2(1100f, 520f));

        overTitleGlow = Txt("TitleGlow", overPanel, "YOU DIED", titleFont, 220, TextAnchor.MiddleCenter, new Color(1f, 0.05f, 0.02f, 0.55f));
        Place(overTitleGlow.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 210f), new Vector2(1400f, 260f));
        AddShadow(overTitleGlow, new Color(1f, 0f, 0f, 0.55f), Vector2.zero, 8);
        overTitle = Txt("Title", overPanel, "YOU DIED", titleFont, 220, TextAnchor.MiddleCenter, Bone);
        Place(overTitle.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 210f), new Vector2(1400f, 260f));
        var sh = overTitle.gameObject.AddComponent<Shadow>();
        sh.effectColor = new Color(0.3f, 0f, 0f, 1f);
        sh.effectDistance = new Vector2(7f, -7f);

        overReason = Txt("Reason", overPanel, "", bodyFont, 30, TextAnchor.MiddleCenter, new Color(0.85f, 0.8f, 0.75f, 0.9f));
        Place(overReason.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 60f), new Vector2(1300f, 50f));

        Image line = Img("Line", overPanel, Blood, null);
        Place(line.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, 20f), new Vector2(520f, 4f));

        Text label = Txt("RoundsLabel", overPanel, "ROUNDS SURVIVED", bodyFont, 30, TextAnchor.MiddleCenter, new Color(0.9f, 0.85f, 0.8f, 0.8f));
        Place(label.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, -25f), new Vector2(800f, 44f));
        overRounds = Txt("Rounds", overPanel, "0", titleFont, 150, TextAnchor.MiddleCenter, Bone);
        Place(overRounds.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, -120f), new Vector2(600f, 170f));
        AddShadow(overRounds, new Color(0.6f, 0f, 0f, 0.8f), new Vector2(4f, -4f), 1);

        overRecord = Txt("Record", overPanel, "NEW RECORD!", titleFont, 54, TextAnchor.MiddleCenter, Gold);
        Place(overRecord.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(330f, -90f), new Vector2(420f, 70f));
        overRecord.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 12f);
        AddShadow(overRecord, new Color(0.5f, 0.3f, 0f, 0.9f), new Vector2(3f, -3f), 1);

        overBest = Txt("Best", overPanel, "", bodyFont, 30, TextAnchor.MiddleCenter, Gold);
        Place(overBest.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, -215f), new Vector2(800f, 44f));

        overRoundsLabel = label;
        overButtons.Add(MakeMenuButton(overPanel, "PLAY AGAIN", new Vector2(-250f, -320f), new Vector2(440f, 82f),
            () => { if (GameManager.Instance) GameManager.Instance.PlayAgain(); }));
        overButtons.Add(MakeMenuButton(overPanel, "MAIN MENU", new Vector2(250f, -320f), new Vector2(440f, 82f),
            () => { if (GameManager.Instance) GameManager.Instance.BackToMenu(); }));
        foreach (MenuButton b in overButtons)
        {
            b.rt.anchorMin = b.rt.anchorMax = b.rt.pivot = new Vector2(0.5f, 0.5f);
            b.rt.anchoredPosition = b.basePos;
            b.label.alignment = TextAnchor.MiddleCenter;
            b.label.rectTransform.offsetMin = Vector2.zero;
        }
        Text hint = Txt("Hint", overPanel, "R = play again", bodyFont, 22, TextAnchor.MiddleCenter, new Color(1f, 1f, 1f, 0.4f));
        overHint = hint;
        Place(hint.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0f, -400f), new Vector2(400f, 30f));

        overGroup.alpha = 0f;
        g.SetActive(false);
    }

    // ================================================================== update

    void Update()
    {
        GameManager gm = GameManager.Instance;
        if (gm == null || root == null) return;
        float dt = Time.unscaledDeltaTime;
        float t = Time.unscaledTime;

        bool inMenu = gm.State == GameManager.GameState.Menu;
        menuGroup.gameObject.SetActive(inMenu);
        if (inMenu) UpdateMenu(t, dt);
        else if (howGroup.gameObject.activeSelf) howGroup.gameObject.SetActive(false);

        UpdateGameOver(gm, t, dt);

        // Film grain jitter + fades.
        noise.rectTransform.anchoredPosition = new Vector2(Random.Range(-60f, 60f), Random.Range(-60f, 60f));
        noise.enabled = inMenu || gm.State == GameManager.GameState.Lost;
        fadeAlpha = Mathf.MoveTowards(fadeAlpha, fadeTarget, dt * (starting ? 2.6f : 1.1f));
        fade.color = new Color(0f, 0f, 0f, fadeAlpha);
        fade.raycastTarget = fadeAlpha > 0.5f;
        if (starting && fadeAlpha >= 1f)
        {
            starting = false;
            if (Net.Active || NetSession.StartSolo()) gm.StartGame();
            fadeTarget = 0f;
        }
        // A joined player: the host started the match, fade in from black.
        if (lastState == GameManager.GameState.Menu && gm.State == GameManager.GameState.Playing && !Net.IsServer)
        {
            fadeAlpha = 1f;
            fadeTarget = 0f;
        }
        lastState = gm.State;

        // Online "play again": stay black while the house reloads, until the host starts the new match.
        if (NetSession.Restarting && gm.State == GameManager.GameState.Menu)
        {
            restartHold += dt;
            fadeAlpha = 1f;
            fadeTarget = 1f;
            if (restartHold > 15f) NetSession.Restarting = false; // the host never started: show the lobby
        }
        else if (restartHold > 0f)
        {
            restartHold = 0f;
            fadeTarget = 0f;
        }
    }

    void UpdateMenu(float t, float dt)
    {
        GameManager gm = GameManager.Instance;
        bestText.text = gm.BestRounds > 0 ? "BEST  " + gm.BestRounds + (gm.BestRounds == 1 ? " ROUND" : " ROUNDS") : "";

        // Title: slow breathing glow + a rare flicker.
        float flicker = Mathf.PerlinNoise(t * 7f, 0.3f) > 0.82f ? 0.35f : 1f;
        title.color = new Color(Bone.r, Bone.g, Bone.b, flicker);
        float glow = 0.35f + 0.2f * Mathf.Sin(t * 1.7f);
        titleGlow.color = new Color(1f, 0.08f, 0.04f, glow * flicker);
        titleGlow.rectTransform.anchoredPosition = new Vector2(130f + Mathf.Sin(t * 13f) * 2f * (1f - flicker), -110f);

        UpdateEmbers(dt);
        float appear = Mathf.Clamp01(1f - fadeAlpha * 1.3f);
        for (int i = 0; i < menuButtons.Count; i++) UpdateButton(menuButtons[i], dt, Mathf.Clamp01(appear * 2f - i * 0.25f));
        UpdateOnline(dt, appear);

        // How to play panel fade.
        bool how = howOpen;
        if (how && !howGroup.gameObject.activeSelf) howGroup.gameObject.SetActive(true);
        howGroup.alpha = Mathf.MoveTowards(howGroup.alpha, how ? 1f : 0f, dt * 5f);
        howGroup.blocksRaycasts = how;
        if (!how && howGroup.alpha <= 0f && howGroup.gameObject.activeSelf) howGroup.gameObject.SetActive(false);

        Keyboard kb = Keyboard.current;
        if (kb != null && !starting)
        {
            bool lobby = Net.Active && NetSession.IsOnline;
            if (how && kb.escapeKey.wasPressedThisFrame) ShowHow(false);
            else if (joinOpen && !lobby)
            {
                if (kb.escapeKey.wasPressedThisFrame) ShowJoin(false);
                else if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) DoJoin();
            }
            else if (!how && !lobby && !NetSession.Busy && kb.enterKey.wasPressedThisFrame && !nameInput.isFocused) OnMenuButton(0);
        }
    }

    GameManager.GameState lastState;
    float restartHold;
    bool howOpen;
    void ShowHow(bool on) { howOpen = on; AudioManager.Play(AudioManager.Sfx.Tick); }

    void OnMenuButton(int i)
    {
        if (starting) return;
        AudioManager.Play(AudioManager.Sfx.Key);
        if (NetSession.Busy && i < 3) return;
        switch (i)
        {
            case 0: starting = true; fadeTarget = 1f; NetSession.Status = ""; break;
            case 1: DoHost(); break;
            case 2: ShowJoin(true); break;
            case 3: ShowHow(true); break;
            case 4: if (GameManager.Instance) GameManager.Instance.Quit(); break;
        }
    }

    void UpdateGameOver(GameManager gm, float t, float dt)
    {
        bool lost = gm.State == GameManager.GameState.Lost;
        if (!lost)
        {
            if (overGroup.gameObject.activeSelf) overGroup.gameObject.SetActive(false);
            overTime = -1f;
            return;
        }
        bool versus = gm.IsVersus;
        if (overTime < 0f)
        {
            overTime = 0f;
            overGroup.gameObject.SetActive(true);
            overReason.text = gm.EndMessage;
            overBest.text = versus ? "" : "BEST  " + gm.BestRounds;
            overRounds.text = "0";
            string title = "YOU DIED";
            if (versus)
            {
                PlayerController w = PlayerController.Find(gm.Winner);
                title = gm.LocalWon ? "YOU WIN" : w != null ? w.DisplayName.ToUpper() + " WINS" : "NOBODY SURVIVED";
            }
            overTitle.text = overTitleGlow.text = title;
            overTitle.color = gm.LocalWon ? Gold : Bone;
            overRoundsLabel.text = versus ? "ROUNDS PLAYED" : "ROUNDS SURVIVED";
            bool host = Net.IsServer;
            overButtons[0].label.text = versus && !host ? "WAITING..." : "PLAY AGAIN";
            overButtons[1].label.text = versus ? "LEAVE" : "MAIN MENU";
            overHint.text = !versus ? "R = play again" : host ? "PLAY AGAIN starts a new match with everyone still here" : "The host can start a new match";
        }
        overTime += dt;

        // Solo: time slows to a stop on the clown over the first second. Online the others play on.
        if (!versus)
        {
            Time.timeScale = Mathf.Lerp(0.25f, 0f, Mathf.Clamp01(overTime / 1.2f));
            if (overTime > 1.2f) Time.timeScale = 0f;
        }

        // Red flash.
        float fl = Mathf.Clamp01(1f - overTime / 0.8f);
        overFlash.color = new Color(0.85f, 0f, 0f, fl * 0.7f);

        // Panel comes in after the slow-mo.
        float k = Mathf.Clamp01((overTime - 1.0f) / 0.6f);
        float e = 1f - Mathf.Pow(1f - k, 3f);
        overGroup.alpha = Mathf.Max(fl * 0.6f, e);
        overPanel.localScale = Vector3.one * Mathf.Lerp(1.25f, 1f, e);
        overPanel.anchoredPosition = new Vector2(0f, Mathf.Sin(t * 0.8f) * 4f);

        // Title shake on arrival.
        float shake = Mathf.Clamp01(1f - (overTime - 1f) / 0.5f) * (k > 0f ? 10f : 0f);
        overTitle.rectTransform.anchoredPosition = new Vector2(Random.Range(-shake, shake), 210f + Random.Range(-shake, shake));
        overTitleGlow.color = new Color(1f, 0.05f, 0.02f, 0.4f + 0.2f * Mathf.Sin(t * 2.2f));

        // Rounds counter rolls up.
        float c = Mathf.Clamp01((overTime - 1.5f) / 0.9f);
        int shown = Mathf.RoundToInt(gm.RoundsSurvived * (1f - Mathf.Pow(1f - c, 2f)));
        string str = shown.ToString();
        if (overRounds.text != str)
        {
            overRounds.text = str;
            if (shown > 0) AudioManager.Play(AudioManager.Sfx.Tick);
        }

        bool rec = gm.NewRecord && c >= 1f;
        overRecord.enabled = rec;
        if (rec) overRecord.rectTransform.localScale = Vector3.one * (1f + 0.08f * Mathf.Sin(t * 8f));

        for (int i = 0; i < overButtons.Count; i++) UpdateButton(overButtons[i], dt, Mathf.Clamp01((overTime - 2.0f - i * 0.12f) / 0.4f));
    }

    // ================================================================== buttons

    MenuButton MakeMenuButton(RectTransform parent, string label, Vector2 pos, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        var b = new MenuButton();
        b.bg = Img(label + "Button", parent, new Color(0.08f, 0.03f, 0.03f, 0.75f), roundSprite);
        b.bg.type = Image.Type.Sliced;
        b.bg.raycastTarget = true;
        b.rt = b.bg.rectTransform;
        b.rt.anchorMin = b.rt.anchorMax = b.rt.pivot = new Vector2(0f, 1f);
        b.rt.sizeDelta = size;
        b.basePos = pos;
        b.rt.anchoredPosition = pos;

        b.accent = Img("Accent", b.rt, Blood, null);
        b.accent.rectTransform.anchorMin = new Vector2(0f, 0.12f);
        b.accent.rectTransform.anchorMax = new Vector2(0f, 0.88f);
        b.accent.rectTransform.pivot = new Vector2(0f, 0.5f);
        b.accent.rectTransform.sizeDelta = new Vector2(6f, 0f);
        b.accent.rectTransform.anchoredPosition = new Vector2(10f, 0f);

        b.label = Txt("Label", b.rt, label, titleFont, 44, TextAnchor.MiddleLeft, Bone);
        Stretch(b.label.rectTransform);
        b.label.rectTransform.offsetMin = new Vector2(36f, 0f);

        Button btn = b.bg.gameObject.AddComponent<Button>();
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(onClick);
        var trig = b.bg.gameObject.AddComponent<EventTrigger>();
        AddTrigger(trig, EventTriggerType.PointerEnter, () => { b.over = true; AudioManager.Play(AudioManager.Sfx.Footstep); });
        AddTrigger(trig, EventTriggerType.PointerExit, () => b.over = false);
        return b;
    }

    static void AddTrigger(EventTrigger trig, EventTriggerType type, System.Action action)
    {
        var entry = new EventTrigger.Entry { eventID = type };
        entry.callback.AddListener(_ => action());
        trig.triggers.Add(entry);
    }

    static void UpdateButton(MenuButton b, float dt, float appear)
    {
        b.hover = Mathf.MoveTowards(b.hover, b.over ? 1f : 0f, dt * 7f);
        float h = b.hover * b.hover * (3f - 2f * b.hover);
        float e = 1f - Mathf.Pow(1f - appear, 3f);
        b.rt.anchoredPosition = b.basePos + new Vector2(h * 26f - (1f - e) * 80f, 0f);
        b.rt.localScale = Vector3.one * (1f + 0.04f * h);
        b.bg.color = Color.Lerp(new Color(0.08f, 0.03f, 0.03f, 0.75f * e), new Color(0.55f, 0.04f, 0.03f, 0.95f * e), h);
        b.label.color = new Color(Bone.r, Bone.g, Bone.b, e);
        b.accent.rectTransform.sizeDelta = new Vector2(6f + 10f * h, 0f);
        b.accent.color = Color.Lerp(Blood, Color.white, h * 0.6f) * new Color(1f, 1f, 1f, e);
        b.bg.raycastTarget = e > 0.5f;
    }

    // ================================================================== embers

    Ember NewEmber(bool anywhere)
    {
        var em = new Ember();
        em.img = Img("Ember", emberLayer, Color.clear, softSprite);
        em.rt = em.img.rectTransform;
        em.rt.anchorMin = em.rt.anchorMax = Vector2.zero;
        ResetEmber(em, anywhere);
        return em;
    }

    void ResetEmber(Ember em, bool anywhere)
    {
        float s = Random.Range(4f, 14f);
        em.rt.sizeDelta = new Vector2(s, s);
        em.rt.anchoredPosition = new Vector2(Random.Range(0f, 1920f), anywhere ? Random.Range(0f, 1080f) : Random.Range(-60f, -10f));
        em.speed = Random.Range(25f, 90f);
        em.sway = Random.Range(10f, 40f);
        em.phase = Random.Range(0f, 10f);
        em.maxLife = Random.Range(6f, 14f);
        em.life = anywhere ? Random.Range(0f, em.maxLife) : 0f;
    }

    void UpdateEmbers(float dt)
    {
        foreach (Ember em in embers)
        {
            em.life += dt;
            Vector2 p = em.rt.anchoredPosition;
            p.y += em.speed * dt;
            p.x += Mathf.Sin(em.life * 1.3f + em.phase) * em.sway * dt;
            em.rt.anchoredPosition = p;
            float a = Mathf.Sin(Mathf.Clamp01(em.life / em.maxLife) * Mathf.PI);
            em.img.color = new Color(1f, 0.35f + 0.3f * Mathf.PerlinNoise(em.phase, em.life), 0.1f, a * 0.75f);
            if (em.life >= em.maxLife || p.y > 1120f) ResetEmber(em, false);
        }
    }

    // ================================================================== helpers

    static Image Img(string name, Transform parent, Color c, Sprite sprite)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Image i = go.GetComponent<Image>();
        i.sprite = sprite;
        i.color = c;
        i.raycastTarget = false;
        return i;
    }

    static Text Txt(string name, Transform parent, string content, Font font, int size, TextAnchor anchor, Color c)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        Text t = go.GetComponent<Text>();
        t.font = font;
        t.text = content;
        t.fontSize = size;
        t.alignment = anchor;
        t.color = c;
        t.raycastTarget = false;
        t.supportRichText = true;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        return t;
    }

    /// <summary>A soft glow made of several outlines spread in a circle.</summary>
    static void AddShadow(Text t, Color c, Vector2 offset, int rings)
    {
        for (int i = 0; i < Mathf.Max(1, rings); i++)
        {
            float a = i * Mathf.PI * 2f / Mathf.Max(1, rings);
            float r = rings > 1 ? 7f : 0f;
            var s = t.gameObject.AddComponent<Shadow>();
            s.effectColor = new Color(c.r, c.g, c.b, c.a / Mathf.Max(1, rings) * 2f);
            s.effectDistance = offset + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
        }
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    static void Place(RectTransform rt, Vector2 anchor, Vector2 position, Vector2 size)
    {
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = anchor;
        rt.anchoredPosition = position;
        rt.sizeDelta = size;
    }

    // ------------------------------------------------------------------ procedural sprites

    static Sprite MakeRoundedSprite(int size, int radius)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float cx = Mathf.Clamp(x + 0.5f, radius, size - radius);
                float cy = Mathf.Clamp(y + 0.5f, radius, size - radius);
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(radius - d)));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(radius, radius, radius, radius));
    }

    static Sprite MakeSoftSprite(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        float r = size * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)) / r;
                float a = Mathf.Clamp01(1f - d);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
    }

    static Sprite MakeGlowSprite(int size)
    {
        var tex = new Texture2D(size, size / 2, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < size / 2; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / (size / 2f) * 2f - 1f;
                float d = Mathf.Sqrt(u * u + v * v);
                float a = Mathf.Clamp01(1f - d);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a * a * a));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size / 2), new Vector2(0.5f, 0.5f));
    }

    static Sprite MakeGradientSprite()
    {
        const int w = 256, h = 4;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int x = 0; x < w; x++)
        {
            float u = x / (float)(w - 1);
            float a = Mathf.Lerp(0.94f, 0.0f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - 0.15f) / 0.6f)));
            Color c = new Color(0.03f, 0.005f, 0.005f, a);
            for (int y = 0; y < h; y++) tex.SetPixel(x, y, c);
        }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f));
    }

    static Sprite MakeVignette()
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var center = new Vector2(size / 2f, size / 2f);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x, y), center) / (size * 0.7f);
                float a = Mathf.SmoothStep(0f, 1f, (d - 0.35f) / 0.65f);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
    }

    static Sprite MakeNoiseSprite(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point };
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float v = Random.value;
                tex.SetPixel(x, y, new Color(v, v, v, Random.value));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
    }

    /// <summary>A blood splatter: a big irregular blob with drips and scattered drops.</summary>
    static Sprite MakeSplatterSprite(int size)
    {
        int w = size * 2, h = size;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color[w * h];
        var rnd = new System.Random(7);
        var blobs = new List<Vector3>();
        blobs.Add(new Vector3(w * 0.5f, h * 0.55f, h * 0.32f));
        for (int i = 0; i < 26; i++)
        {
            float a = (float)rnd.NextDouble() * Mathf.PI * 2f;
            float d = (float)rnd.NextDouble() * h * 0.42f;
            blobs.Add(new Vector3(w * 0.5f + Mathf.Cos(a) * d * 1.9f, h * 0.55f + Mathf.Sin(a) * d * 0.8f, h * (0.03f + 0.11f * (float)rnd.NextDouble())));
        }
        for (int i = 0; i < 70; i++)
            blobs.Add(new Vector3((float)rnd.NextDouble() * w, (float)rnd.NextDouble() * h, h * (0.006f + 0.018f * (float)rnd.NextDouble())));
        var drips = new List<Vector3>();
        for (int i = 0; i < 9; i++)
            drips.Add(new Vector3(w * (0.3f + 0.4f * (float)rnd.NextDouble()), h * (0.1f + 0.35f * (float)rnd.NextDouble()), 2f + 5f * (float)rnd.NextDouble()));

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float field = 0f;
                foreach (Vector3 b in blobs)
                {
                    float dx = x - b.x, dy = y - b.y;
                    field += b.z * b.z / (dx * dx + dy * dy + 1f);
                }
                foreach (Vector3 d in drips)
                {
                    if (y < d.y || y > h * 0.55f) continue;
                    float dx = Mathf.Abs(x - d.x);
                    if (dx < d.z) field += 1.2f * (1f - dx / d.z);
                }
                float n = Mathf.PerlinNoise(x * 0.05f, y * 0.05f) * 0.35f;
                float a = Mathf.Clamp01((field + n - 1f) * 4f);
                float shade = 0.75f + 0.25f * Mathf.PerlinNoise(x * 0.02f + 3f, y * 0.02f);
                px[y * w + x] = new Color(shade, shade, shade, a);
            }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f));
    }
}
