using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using System.IO;

public static class BuildDas
{
    public static void Bake()
    {
        const BuildTarget target=BuildTarget.StandaloneWindows64;
        PlayerSettings.SetUseDefaultGraphicsAPIs(target,false);
        PlayerSettings.SetGraphicsAPIs(target,new[]{GraphicsDeviceType.Direct3D11,GraphicsDeviceType.Direct3D12,GraphicsDeviceType.Vulkan});
        Directory.CreateDirectory("Output");
        var shader=AssetDatabase.LoadAssetAtPath<Shader>("Assets/Huntsmen.shader");
        if (shader) foreach(var message in ShaderUtil.GetShaderMessages(shader)) Debug.Log("DAS shader "+message.line+" "+message.message);
        if (!shader || ShaderUtil.ShaderHasError(shader)) throw new System.Exception("Huntsmen shader failed import");
        var rim=AssetDatabase.LoadAssetAtPath<Shader>("Assets/HmdRim.shader");
        if (rim) foreach(var message in ShaderUtil.GetShaderMessages(rim)) Debug.Log("HMD rim shader "+message.line+" "+message.message);
        if (!rim || ShaderUtil.ShaderHasError(rim)) throw new System.Exception("HMD rim shader failed import");
        var spec=new AssetBundleBuild { assetBundleName="huntsmen.das", assetNames=new[]{"Assets/Huntsmen.shader","Assets/HmdRim.shader"} };
        var manifest=BuildPipeline.BuildAssetBundles("Output",new[]{spec},
            BuildAssetBundleOptions.ChunkBasedCompression|BuildAssetBundleOptions.StrictMode|BuildAssetBundleOptions.ForceRebuildAssetBundle,target);
        if (!manifest || ShaderUtil.ShaderHasError(shader)) throw new System.Exception("DAS compilation failed");
    }
}
