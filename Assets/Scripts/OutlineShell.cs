using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Colored outline around an object: a slightly bigger copy of every visible mesh part, drawn inside-out with an
/// unlit HDR color (only the rim shows, and the bloom makes it glow). Used for the hiding-phase hints:
/// blue = cabinet to search, green = free hiding spot, red = spot the clown already searched.
/// </summary>
public class OutlineShell
{
    readonly List<GameObject> parts = new List<GameObject>();
    readonly Material mat;
    bool on;

    public OutlineShell(Transform root, float grow)
    {
        Shader s = Shader.Find("Universal Render Pipeline/Unlit");
        if (s == null) s = Shader.Find("Unlit/Color");
        mat = new Material(s) { name = "OutlineShell (runtime)" };
        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 1f); // back faces only = inside-out shell

        foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null || mf.gameObject.name == "Outline") continue;
            MeshRenderer mr = mf.GetComponent<MeshRenderer>();
            if (mr == null || !mr.enabled) continue; // hidden parts (e.g. primitives replaced by a model) get no rim
            var go = new GameObject("Outline");
            go.transform.SetParent(mf.transform, false);
            Vector3 sc = mf.transform.lossyScale;
            Vector3 size = Vector3.Scale(mf.sharedMesh.bounds.size, new Vector3(Mathf.Abs(sc.x), Mathf.Abs(sc.y), Mathf.Abs(sc.z)));
            // Grow by a fixed world amount on each axis, so thin parts get a visible rim too.
            go.transform.localScale = new Vector3(
                1f + grow * 2f / Mathf.Max(0.02f, size.x),
                1f + grow * 2f / Mathf.Max(0.02f, size.y),
                1f + grow * 2f / Mathf.Max(0.02f, size.z));
            // Keep the shell centered on the mesh, even when its pivot is not in the middle (imported models).
            Vector3 c = mf.sharedMesh.bounds.center;
            go.transform.localPosition = c - Vector3.Scale(c, go.transform.localScale);
            go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
            var r = go.AddComponent<MeshRenderer>();
            var ms = new Material[Mathf.Max(1, mf.sharedMesh.subMeshCount)]; // imported models: one per sub-mesh
            for (int i = 0; i < ms.Length; i++) ms[i] = mat;
            r.sharedMaterials = ms;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.SetActive(false);
            parts.Add(go);
        }
    }

    /// <summary>strong = the player can use it right now (brighter, faster pulse).</summary>
    public void Show(bool show, Color color, bool strong)
    {
        if (show)
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * (strong ? 6f : 2.2f));
            float k = strong ? Mathf.Lerp(2.4f, 4f, pulse) : Mathf.Lerp(1.1f, 1.8f, pulse);
            Color c = color * k;
            c.a = 1f;
            mat.color = c;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
        }
        if (show == on) return;
        on = show;
        foreach (GameObject go in parts) if (go) go.SetActive(show);
    }
}
