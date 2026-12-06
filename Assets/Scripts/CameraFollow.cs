using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Isometric camera that follows the target (the player), and switches to the killer
/// while he is hunting (chase phase), so you can watch him search.
/// Right mouse button + drag: orbit around the player (full 360 degrees horizontally, pitch limited).
/// Mouse wheel: zoom in / out (limited).
/// Online: the target is the local player. A caught player watches the clown (or another player; TAB / click switches).
/// Uses only the new Input System (the legacy UnityEngine.Input class is disabled in this project).
/// </summary>
public class CameraFollow : MonoBehaviour
{
    public Transform target;

    [Tooltip("Downward tilt in degrees (start value).")]
    public float pitch = 52f;
    [Tooltip("Horizontal angle in degrees (start value, 45 = isometric).")]
    public float yaw = 45f;
    public float distance = 24f;
    public float smoothTime = 0.25f;

    [Header("Killer focus")]
    [Tooltip("While the killer is hunting, the camera centers on him instead of the player.")]
    public bool followKillerWhenHunting = true;
    [Tooltip("Smooth time of the glide when the camera switches between player and killer.")]
    public float switchSmoothTime = 0.7f;

    [Header("Rotation (right mouse button + drag)")]
    [Tooltip("Degrees per pixel of mouse movement.")]
    public float rotationSpeed = 0.2f;
    [Tooltip("If true, the camera can circle all the way around the player.")]
    public bool unlimitedYaw = true;
    [Tooltip("Only used when Unlimited Yaw is off: max degrees left/right from the start angle.")]
    public float maxYawOffset = 50f;
    [Tooltip("Max degrees the camera can go DOWN (flatter view) from the start angle.")]
    public float maxPitchDown = 20f;
    [Tooltip("Max degrees the camera can go UP (more top-down) from the start angle.")]
    public float maxPitchUp = 15f;

    [Header("Zoom (mouse wheel)")]
    [Tooltip("Distance change per wheel notch.")]
    public float zoomStep = 2.5f;
    public float minDistance = 12f;
    public float maxDistance = 34f;
    [Tooltip("How fast the zoom eases to its target (higher = snappier).")]
    public float zoomSmoothing = 12f;

    float baseYaw;
    float basePitch;
    float targetDistance;
    Vector3 followPoint;     // smoothed position of the target
    Vector3 followVelocity;
    Transform currentFocus;
    float switchUntil;
    float menuYaw = 30f;
    bool menuWasOn;

    public static CameraFollow Instance { get; private set; }
    Transform overrideFocus;
    float overrideUntil;

    void Awake() { Instance = this; }

    /// <summary>Moves the camera to look at something (e.g. the exit that just opened) for a few seconds of game time.</summary>
    public void FocusOn(Transform t, float seconds)
    {
        overrideFocus = t;
        overrideUntil = Time.time + seconds; // game time: pausing does not cut the shot short
    }

    Transform deathFocus;

    /// <summary>Game over: the camera closes in on the clown (works while time slows to a stop).</summary>
    public void DeathShot(Transform killer)
    {
        deathFocus = killer;
        targetDistance = minDistance;
    }

    [Header("Main menu")]
    public Vector3 menuCenter = new Vector3(0f, 0f, 4f);
    public float menuDistance = 46f;
    public float menuPitch = 38f;
    public float menuOrbitSpeed = 5f;

    bool Overriding => overrideFocus != null && Time.time < overrideUntil;

    /// <summary>Spectating: the player being watched (null = the clown).</summary>
    public PlayerController Watched { get; private set; }

    /// <summary>The local player, or the killer while he is hunting (or who a caught player watches).</summary>
    Transform GetFocus()
    {
        if (deathFocus != null) return deathFocus;
        if (Overriding) return overrideFocus;
        PlayerController me = PlayerController.Instance;
        KillerAI killer = KillerAI.Instance;
        bool killerOut = killer != null && killer.IsHunting;
        // Driving away: watch the car.
        if (CarEscape.Running && CarEscape.Driver != null && CarEscape.Driver == me && CarEscape.CarTransform != null) return CarEscape.CarTransform;
        // Caught or gone for this round: watch the others.
        GameManager gm = GameManager.Instance;
        if (me != null && !me.InHouse && gm != null && gm.IsPlaying)
        {
            if (Watched != null && Watched.InHouse) return Watched.transform;
            if (killerOut) return killer.transform;
            foreach (PlayerController p in PlayerController.All) if (p != null && p.InHouse) return p.transform;
            return killer != null && killerOut ? killer.transform : target;
        }
        // While the player runs for the exit, watch the player, not the clown.
        if (me != null && me.IsEscaping) return target;
        if (CarEscape.Running) return target;
        if (followKillerWhenHunting && killerOut) return killer.transform;
        return target;
    }

    /// <summary>Spectating: the next one to watch (the clown, then each player still in the house).</summary>
    void CycleWatched()
    {
        var list = new System.Collections.Generic.List<PlayerController>();
        foreach (PlayerController p in PlayerController.All) if (p != null && p.InHouse) list.Add(p);
        list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        int i = Watched != null ? list.IndexOf(Watched) : -1;
        Watched = i + 1 < list.Count ? list[i + 1] : null; // past the last player: back to the clown
    }

    void Start()
    {
        baseYaw = yaw;
        basePitch = pitch;
        distance = Mathf.Clamp(distance, minDistance, maxDistance);
        targetDistance = distance;
        SnapToTarget();
    }

    void LateUpdate()
    {
        if (PlayerController.Instance != null) target = PlayerController.Instance.transform;

        // Main menu (and the lobby): a slow orbit around the whole house.
        GameManager gm = GameManager.Instance;
        if (gm != null && gm.State == GameManager.GameState.Menu || !target)
        {
            menuYaw += menuOrbitSpeed * Time.unscaledDeltaTime;
            Quaternion mrot = Quaternion.Euler(menuPitch, menuYaw, 0f);
            transform.rotation = mrot;
            transform.position = menuCenter - mrot * Vector3.forward * menuDistance;
            if (target) followPoint = target.position;
            menuWasOn = true;
            return;
        }
        if (menuWasOn) { menuWasOn = false; SnapToTarget(); }

        // Spectating: TAB or a left click switches who is watched.
        PlayerController me = PlayerController.Instance;
        if (me != null && !me.Alive && gm != null && gm.IsPlaying)
        {
            bool tab = Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame;
            bool click = Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame
                         && (UnityEngine.EventSystems.EventSystem.current == null || !UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject());
            if (tab || click) CycleWatched();
        }
        else Watched = null;

        // Time.timeScale is 0 while paused and on the YOU DIED / YOU ESCAPED screens:
        // the camera must not move then (the wheel would also move the volume slider).
        bool inputAllowed = Time.timeScale > 0f;
        Mouse mouse = Mouse.current;

        if (inputAllowed && mouse != null)
        {
            // Orbit with the right mouse button, limited around the start angle.
            if (mouse.rightButton.isPressed)
            {
                Vector2 delta = mouse.delta.ReadValue();
                yaw += delta.x * rotationSpeed;
                pitch -= delta.y * rotationSpeed;
                ClampAngles();
            }

            // Zoom with the wheel; only the sign is used, so every mouse/OS behaves the same.
            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.01f)
                targetDistance = Mathf.Clamp(targetDistance - Mathf.Sign(scroll) * zoomStep, minDistance, maxDistance);
        }

        // The zoom eases even if the game gets paused mid-move (unscaled time).
        distance = Mathf.Lerp(distance, targetDistance, 1f - Mathf.Exp(-zoomSmoothing * Time.unscaledDeltaTime));

        // Only the follow point is smoothed; the orbit offset is applied directly,
        // so rotating and zooming feel instant and the player stays centered.
        Transform focus = GetFocus();
        if (focus == null) return;
        if (focus != currentFocus)
        {
            currentFocus = focus;
            switchUntil = Time.unscaledTime + switchSmoothTime * 1.5f; // slower glide while switching
        }
        bool overriding = Overriding || deathFocus != null;
        float smooth = overriding ? 0.3f : (Time.unscaledTime < switchUntil ? switchSmoothTime : smoothTime);
        followPoint = Vector3.SmoothDamp(followPoint, focus.position, ref followVelocity, smooth, Mathf.Infinity, Time.unscaledDeltaTime);
        ApplyTransform();
    }

    /// <summary>Jump straight to the follow position (used at start and after a restart).</summary>
    public void SnapToTarget()
    {
        if (!target) return;
        currentFocus = GetFocus();
        if (currentFocus == null) return;
        followPoint = currentFocus.position;
        followVelocity = Vector3.zero;
        switchUntil = 0f;
        ApplyTransform();
    }

    void ClampAngles()
    {
        if (unlimitedYaw) yaw = Mathf.Repeat(yaw, 360f);
        else yaw = Mathf.Clamp(yaw, baseYaw - maxYawOffset, baseYaw + maxYawOffset);
        pitch = Mathf.Clamp(pitch, basePitch - maxPitchDown, basePitch + maxPitchUp);
    }

    void ApplyTransform()
    {
        Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
        transform.rotation = rot;
        transform.position = followPoint - rot * Vector3.forward * distance;
    }
}
