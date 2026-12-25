using System.Diagnostics.CodeAnalysis;

namespace OpenCode.Sdk.Internal;

/// <summary>Names a model's internal converter for <see cref="OpenCodeJsonConverter"/>. It stands on the model, so a trimmed application keeps only the converters of the models that it uses.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false)]
internal sealed class ModelConverterAttribute([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type converterType) : Attribute
{
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type ConverterType { get; } = converterType;
}
