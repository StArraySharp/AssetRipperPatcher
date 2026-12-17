using AssetRipperPatcher.Shader.AssetRipper.Export.Modules.Shaders.Exporters;
using NUnit.Framework;
using ShaderRipper;

namespace AssetRipperPatcher.Tests;

public class ShaderGlobalsReflectionTests
{
    [Test]
    public void EquivalentBufferSizesDoNotMixTileBlurPasses()
    {
        var blur = Globals(Member("_MainTex_TexelSize", 32, 4), Member("_BlurSize", 48), Member("_Pass", 52));
        var composite = Globals(Member("_BaseTint", 32, 4), Member("_BlurTint", 48, 4));
        var shader = new ShaderModel
        {
            SubShaders = [new ShaderSubShader { Passes = [Pass(blur), Pass(composite)] }],
        };

        ShaderModelBridge.MergeGlobalsReflection(shader);

        Assert.That(blur.Members.Select(member => member.Name),
            Is.EqualTo(new[] { "_MainTex_TexelSize", "_BlurSize", "_Pass" }));
        Assert.That(composite.Members.Select(member => member.Name), Is.EqualTo(new[] { "_BaseTint", "_BlurTint" }));
    }

    [Test]
    public void VariantMergeFillsUnusedSlotsWithoutOverwritingVectorComponents()
    {
        var tint = Globals(Member("_Tint", 16, 4));
        var scalar = Globals(Member("_Scalar", 20), Member("_OtherParameter", 32));
        var shader = new ShaderModel
        {
            SubShaders = [new ShaderSubShader { Passes = [Pass(tint, scalar)] }],
        };

        ShaderModelBridge.MergeGlobalsReflection(shader);

        Assert.That(tint.Members.Select(member => member.Name), Is.EqualTo(new[] { "_Tint", "_OtherParameter" }));
        Assert.That(scalar.Members.Select(member => member.Name), Is.EqualTo(new[] { "_Scalar", "_OtherParameter" }));
    }

    private static ShaderPass Pass(params ShaderConstantBufferInfo[] buffers) =>
        new() { SubPrograms = buffers.Select(buffer => new ShaderSubProgramInfo { ConstantBuffers = [buffer] }).ToList() };

    private static ShaderConstantBufferInfo Globals(params ShaderConstantBufferMember[] members) =>
        new() { Name = "$Globals", Size = 64, Members = [.. members] };

    private static ShaderConstantBufferMember Member(string name, int offset, int width = 1) =>
        new() { Name = name, Offset = offset, Dim = width };
}
