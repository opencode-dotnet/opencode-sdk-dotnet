namespace OpenCode.Sdk.Tools.Tests.Support;

/// <summary>
/// A query parameter's plain one-value string enum, and each one-fact change that keeps it outside the generated
/// enum binding. Ingestion and binding tests share these inputs and keep their own expectations.
/// </summary>
internal static class OneValueQueryShapes
{
    public const string Component = "Widget.Include";

    public static void Plain(SchemaBuilder schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        _ = schema.Type("string").Enum("files");
    }

    public static Action<SchemaBuilder> Outside(string shape) => shape switch
    {
        "const" => static schema => schema.Type("string").Const("files"),
        "formatted" => static schema => schema.Type("string").Enum("files").Format("token"),
        "boolean" => static schema => schema.Type("boolean").BooleanEnum(true),
        "number" => static schema => schema.Type("number").Raw("enum", "[3]"),
        "nullable" => static schema => schema.AnyOf(Plain, static branch => branch.Type("null")),
        "wrapped" => static schema => schema.AnyOf(Plain),
        "referenced" => static schema => schema.Ref(Component),
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Unknown one-value row."),
    };
}
