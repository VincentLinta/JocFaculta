using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The cinematic sunset look, applied at runtime (called from GridManager.Awake): a low orange sun with long soft
/// shadows, warm interior lamps (the brightest ones cast soft shadows), trilight ambient, warm haze, and a filmic
/// post-processing stack (ACES, bloom, split toning, vignette, a light tilt-shift depth of field, grain).
/// Works on a runtime copy of the volume profile, so the assets on disk stay untouched.
/// On the main menu the background gets a heavy blur.
/// </summary>
public class SunsetLighting : MonoBehaviour
{
    public static readonly Color SunColor = new Color(1f, 0.82f, 0.66f);
    public static readonly Color LampColor = new Color(1f, 0.66f, 0.38f);

    [Tooltip("How many of the brightest lamps cast soft shadows (each one costs 6 shadow maps).")]
    public int shadowLamps = 6;

    DepthOfField dof;
    float menuBlur = -1f;

    public static void Apply(GameObject host)
    {
        var s = host.GetComponent<SunsetLighting>();
        if (s == null) s = host.AddComponent<SunsetLighting>();
        s.Setup();
    }

    void Setup()
    {
        // Ambient: purple sky, warm horizon, dark ground. Warm haze in the distance.
        RenderSettings.skybox = null;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.62f, 0.62f, 0.75f);
        RenderSettings.ambientEquatorColor = new Color(0.62f, 0.52f, 0.45f);
        RenderSettings.ambientGroundColor = new Color(0.3f, 0.25f, 0.22f);
        RenderSettings.reflectionIntensity = 0.5f;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.62f, 0.42f, 0.36f);
        RenderSettings.fogStartDistance = 55f;
        RenderSettings.fogEndDistance = 150f;

        // Late-afternoon sun from the west: warm light and long soft shadows across the rooms.
        bool sunSet = false;
        var lamps = new List<Light>();
        foreach (Light l in FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (l.type == LightType.Directional)
            {
                l.color = SunColor;
                l.intensity = 2.0f;
                l.shadows = LightShadows.Soft;
                l.shadowStrength = 0.82f;
                l.shadowBias = 0.03f;
                l.shadowNormalBias = 0.3f;
                if (!sunSet)
                {
                    l.transform.rotation = Quaternion.Euler(52f, 62f, 0f);
                    sunSet = true;
                }
                continue;
            }
            if (l.type != LightType.Point) continue;
            // Warm the white-ish lamps; keep colored lights (red emergency, exits, clown nose...) as they are.
            Color.RGBToHSV(l.color, out float h, out float sat, out float v);
            if (sat < 0.7f && l.gameObject.scene == gameObject.scene)
            {
                l.color = Color.Lerp(l.color, LampColor, 0.4f);
                l.intensity *= 1.25f;
                if (l.gameObject.activeInHierarchy && l.enabled) lamps.Add(l);
            }
        }
        lamps.Sort((a, b) => (b.intensity * b.range).CompareTo(a.intensity * a.range));
        for (int i = 0; i < lamps.Count; i++)
        {
            bool cast = i < shadowLamps;
            lamps[i].shadows = cast ? LightShadows.Soft : LightShadows.None;
            if (cast)
            {
                lamps[i].shadowStrength = 0.7f;
                lamps[i].shadowNearPlane = 0.2f;
            }
        }

        Camera cam = Camera.main;
        if (cam != null)
        {
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.16f, 0.1f, 0.09f);
            cam.allowHDR = true;
            cam.allowMSAA = true;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data != null)
            {
                data.renderPostProcessing = true;
                data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                data.antialiasingQuality = AntialiasingQuality.High;
                data.renderShadows = true;
            }
        }

        foreach (Volume vol in FindObjectsByType<Volume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (!vol.isGlobal) continue;
            VolumeProfile p = vol.profile; // instanced copy
            if (p == null) continue;
            SetupProfile(p);
            break;
        }
        Debug.Log("[Sunset] Cinematic sunset lighting applied.");
    }

    static T Get<T>(VolumeProfile p) where T : VolumeComponent
    {
        if (!p.TryGet(out T c)) c = p.Add<T>(true);
        c.active = true;
        return c;
    }

    void SetupProfile(VolumeProfile p)
    {
        var tone = Get<Tonemapping>(p);
        tone.mode.Override(TonemappingMode.ACES);

        var bloom = Get<Bloom>(p);
        bloom.threshold.Override(0.95f);
        bloom.intensity.Override(0.75f);
        bloom.scatter.Override(0.68f);
        bloom.tint.Override(new Color(1f, 0.86f, 0.75f));
        bloom.highQualityFiltering.Override(true);

        var ca = Get<ColorAdjustments>(p);
        ca.postExposure.Override(0.55f);
        ca.contrast.Override(10f);
        ca.saturation.Override(4f);
        ca.colorFilter.Override(Color.white);

        var wb = Get<WhiteBalance>(p);
        wb.temperature.Override(4f);
        wb.tint.Override(0f);

        var split = Get<SplitToning>(p);
        split.shadows.Override(new Color(0.45f, 0.5f, 0.58f));
        split.highlights.Override(new Color(0.75f, 0.62f, 0.5f));
        split.balance.Override(0f);

        if (p.TryGet(out LiftGammaGain lgg)) lgg.active = false; // the scene profile's own grade tinted everything red

        var vig = Get<Vignette>(p);
        vig.intensity.Override(0.3f);
        vig.smoothness.Override(0.45f);
        vig.color.Override(new Color(0.05f, 0.01f, 0.01f));

        dof = Get<DepthOfField>(p);
        dof.mode.Override(DepthOfFieldMode.Gaussian);
        dof.highQualitySampling.Override(true);
        SetBlur(false);

        var grain = Get<FilmGrain>(p);
        grain.type.Override(FilmGrainLookup.Thin1);
        grain.intensity.Override(0.14f);
        grain.response.Override(0.75f);

        var chroma = Get<ChromaticAberration>(p);
        chroma.intensity.Override(0.06f);

        if (p.TryGet(out MotionBlur mb)) mb.active = false;
    }

    void SetBlur(bool menu)
    {
        if (dof == null) return;
        float target = menu ? 1f : 0f;
        if (Mathf.Approximately(menuBlur, target)) return;
        menuBlur = target;
        // Game: a slight "diorama" blur on the far (top) part of the screen. Menu: strong blur behind the title.
        dof.gaussianStart.Override(menu ? 8f : 30f);
        dof.gaussianEnd.Override(menu ? 46f : 62f);
        dof.gaussianMaxRadius.Override(menu ? 1.5f : 1f);
    }

    void Update()
    {
        GameManager gm = GameManager.Instance;
        SetBlur(gm != null && gm.State == GameManager.GameState.Menu);
    }
}
