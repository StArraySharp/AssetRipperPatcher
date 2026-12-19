using AssetRipperPatcher.Patches;
using NUnit.Framework;

namespace AssetRipperPatcher.Tests;

public class VideoBloomTests
{
    private const string Source = """
        public class VideoBloom : PostEffectsBase
        {
            private void BloomBlit()
            {
                for (;;)
                {
                    Graphics.Blit(renderTexture, renderTexture2, videoBloomMaterial, 0);
                    RenderTexture.ReleaseTemporary(renderTexture);
                    renderTexture = renderTexture2;
                    num4 *= 1.4142135f;
                }
                RenderTexture.ReleaseTemporary(renderTexture2);
                Graphics.Blit(renderTexture, blur1, videoBloomMaterial, 1);
                if (blur2 != null)
                {
                    for (;;)
                    {
                        Graphics.Blit(renderTexture, renderTexture3, videoBloomMaterial, 0);
                        RenderTexture.ReleaseTemporary(renderTexture);
                        renderTexture = renderTexture3;
                        num4 *= 1.4142135f;
                    }
                    RenderTexture.ReleaseTemporary(renderTexture3);
                    Graphics.Blit(renderTexture, blur2, videoBloomMaterial, 1);
                }
                RenderTexture.ReleaseTemporary(renderTexture);
            }
            private void OnRenderImage()
            {
                RenderTexture.ReleaseTemporary(renderTexture2);
            }
        }
        """;

    [Test]
    public void ReleasesOnlyPreviousAndFinalOwners()
    {
        string fixedScript = VideoBloomPatch.Repair(Source);
        string method = fixedScript[..fixedScript.IndexOf("private void OnRenderImage", StringComparison.Ordinal)];
        Assert.That(method, Does.Not.Contain("ReleaseTemporary(renderTexture2)").And.Not.Contain("ReleaseTemporary(renderTexture3)"));
        Assert.That(method.Split("ReleaseTemporary(renderTexture);"), Has.Length.EqualTo(4));
        Assert.That(fixedScript, Does.Contain("ReleaseTemporary(renderTexture2);"));
        Assert.That(VideoBloomPatch.Repair(fixedScript), Is.EqualTo(fixedScript));
    }

    [Test]
    public void DoesNotModifyOtherOwnershipPatterns()
    {
        var changed = Source.Replace("renderTexture = renderTexture3;", "renderTexture = other;");
        Assert.That(VideoBloomPatch.Repair(changed), Is.EqualTo(changed));
    }
}
