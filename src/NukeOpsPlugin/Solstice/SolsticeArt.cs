using System;
using System.IO;
using System.Linq;
using UnityEngine;

// Visual-only replacement. Reuse the existing renderer so visibility and bay animation stay native.
// The shape comes from model.py (Solstice.bin), colour, relief and gloss from paint.py.
internal static class SolsticeArt
{
    internal const string MeshName = "Solstice low visibility";
    static readonly Vector3 Seat = new Vector3(0, -.06f, -.22f);      // the bomb's place in the stock bomb's frame: top at the height the old model had
    static Vector3[] rest, move, normals;
    static Vector4[] tangents;
    static Vector2[] uv;
    static int[] tris;
    static Material paint;

    static MeshFilter Model(GameObject go) => go.GetComponentsInChildren<MeshFilter>(true)
        .Single(f => f.sharedMesh && f.GetComponent<MeshRenderer>());

    static byte[] Data(string name)
    {
        using (var stream = typeof(SolsticeArt).Assembly.GetManifestResourceStream(name))
        using (var reader = new BinaryReader(stream))
            return reader.ReadBytes((int)stream.Length);
    }

    static Texture2D Map(string name, bool linear)
    {
        var map = new Texture2D(4, 4, TextureFormat.DXT5, true, linear) {name = "Solstice " + name, anisoLevel = 8};
        if (!map.LoadImage(Data(name), true)) throw new InvalidDataException(name);
        return map;
    }

    // Same size and scale as the stock icon it replaces.
    internal static Sprite Icon(Sprite stock)
    {
        var map = new Texture2D(4, 4, TextureFormat.RGBA32, false) {name = "Solstice icon"};
        if (!map.LoadImage(Data("Solstice_Icon.png"), true)) throw new InvalidDataException("Solstice_Icon.png");
        var icon = Sprite.Create(map, new Rect(0, 0, map.width, map.height), new Vector2(.5f, .5f), stock ? stock.pixelsPerUnit : 100);
        icon.name = "HW_Solstice_Icon";
        return icon;
    }

    static void Load()
    {
        using (var r = new BinaryReader(new MemoryStream(Data("Solstice.bin"))))
        {
            int n = r.ReadInt32(), m = r.ReadInt32();
            rest = new Vector3[n]; move = new Vector3[n]; normals = new Vector3[n]; uv = new Vector2[n]; tris = new int[m];
            Vector3 V() => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) { rest[i] = V() + Seat; normals[i] = V(); uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle()); move[i] = V(); }
            for (int i = 0; i < m; i++) tris[i] = r.ReadInt32();
        }
    }

    internal static void Apply(GameObject mounted, GameObject free)
    {
        if (rest == null) Load();
        if (!paint)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (!shader) throw new InvalidOperationException("Missing URP Lit");
            paint = new Material(shader) {name = "Solstice graphite"};
            paint.SetTexture("_BaseMap", Map("Solstice.png", false));
            paint.SetTexture("_BumpMap", Map("Solstice_N.png", true));
            paint.EnableKeyword("_NORMALMAP");
            paint.SetTexture("_MetallicGlossMap", Map("Solstice_S.png", true));
            paint.EnableKeyword("_METALLICSPECGLOSSMAP");
            paint.SetFloat("_Smoothness", 1);
        }
        foreach (var go in new[] {mounted, free})
        {
            var f = Model(go);
            f.sharedMesh = Pose(0);
            if (go == free) f.gameObject.AddComponent<SolsticeFold>();
            f.GetComponent<MeshRenderer>().sharedMaterial = paint;
        }
    }

    internal static bool Check(GameObject mounted, GameObject free, GameObject original, GameObject stockFree)
    {
        var mesh = Pose(0);
        return mesh && paint && Model(free).GetComponent<SolsticeFold>() &&
            !Model(mounted).GetComponent<SolsticeFold>() && Model(mounted).sharedMesh == mesh && Model(free).sharedMesh == mesh &&
            Model(original).sharedMesh != mesh && Model(stockFree).sharedMesh != mesh &&
            Model(free).GetComponent<MeshRenderer>().sharedMaterial == paint &&
            Model(mounted).GetComponent<MeshRenderer>().sharedMaterial == paint &&
            Pose(1).bounds.size.x > mesh.bounds.size.x + .12f;
    }

    // The four fins slide out of their slots; the body never moves.
    const int Frames = 24;
    static readonly Mesh[] poses = new Mesh[Frames + 1];
    internal static Mesh Pose(float t)
    {
        int i = Mathf.RoundToInt(Mathf.Clamp01(t) * Frames);
        if (poses[i]) return poses[i];
        var at = new Vector3[rest.Length];
        for (int k = 0; k < at.Length; k++) at[k] = rest[k] + move[k] * ((float)i / Frames);
        var mesh = new Mesh {name = MeshName, vertices = at, normals = normals, uv = uv, triangles = tris};
        if (tangents == null) { mesh.RecalculateTangents(); tangents = mesh.tangents; }
        else mesh.tangents = tangents;
        mesh.RecalculateBounds();
        return poses[i] = mesh;
    }
}

// Only the free cosmetic renderer animates. Re-enable resets pooled copies.
public sealed class SolsticeFold : MonoBehaviour
{
    MeshFilter model;
    float elapsed;
    void OnEnable()
    {
        model = GetComponent<MeshFilter>();
        elapsed = 0;
        model.sharedMesh = SolsticeArt.Pose(0);
    }
    void Update()
    {
        if (elapsed >= .75f) return;
        elapsed += Time.deltaTime;
        model.sharedMesh = SolsticeArt.Pose(Mathf.SmoothStep(0, 1, (elapsed - .25f) / .50f));
    }
}
