namespace OpenCode.Sdk.Tests.Plugins.Support;

internal static class PluginGuiData
{
    public const string PluginId = "acme.gui";
    public const string Revision = "a b/c+d";
    public const string IdOnlyUri = "http://localhost:4096/api/plugin/gui?id=acme.gui";
    public const string FilesUri = "http://localhost:4096/api/plugin/gui?id=acme.gui&include=files&revision=a%20b%2Fc%2Bd";
    public const string FolderLimitError = "plugin folder exceeds 512 file limit";
    public const string BaseBundle = "{" + BaseFields + "}";
    public const string EmptyFilesBundle = "{" + BaseFields + ",\"files\":[]}";
    public const string FilesErrorBundle = "{" + BaseFields + ",\"filesError\":\"" + FolderLimitError + "\"}";
    public const string UnsortedFilesFixture = "Plugins.gui-files-unsorted.json";
    public const string FirstPath = "ui/b.js";
    public const string FirstContent = "export const b = 1";
    public const string SecondPath = "a.css";
    public const string SecondContent = "a { color: red }";
    public const string ThirdPath = "plugin.toml";
    public const string ThirdContent = "name = \"acme\"";

    private const string BaseFields =
        "\"directory\":\"/p/acme\",\"manifest\":\"/p/acme/plugin.toml\",\"revision\":\"r1\",\"options\":{}";
}
