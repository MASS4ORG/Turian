namespace Turian.Engine.Core;

/// <summary>How a material uses the alpha of its base color, following the glTF 2.0 alpha modes.</summary>
public enum AlphaMode
{
    /// <summary>The surface is fully opaque; alpha is ignored.</summary>
    Opaque,

    /// <summary>Fragments below <see cref="MaterialAsset.AlphaCutoff"/> are discarded; the rest are opaque.</summary>
    Mask,

    /// <summary>Alpha blends over what lies behind; drawn after opaque geometry, back to front, without depth writes.</summary>
    Blend,
}
