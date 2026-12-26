using System.IO.Abstractions;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;

namespace OpenCode.Sdk.Tools.Generator.Ingestion;

internal sealed class SpecReader(IFileSystem fileSystem)
{
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public async Task<LoadedSpec> LoadAsync(string specPath, IngestionErrorCollector errors, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(specPath);
        ArgumentNullException.ThrowIfNull(errors);

        if (!_fileSystem.File.Exists(specPath))
        {
            errors.Add("document", $"spec file was not found — {specPath}");
            errors.ThrowIfAny();
        }

        ReadResult result;
        JsonNode raw;
        try
        {
            var stream = _fileSystem.File.OpenRead(specPath);
            await using (stream.ConfigureAwait(false))
            {
                result = await OpenApiDocument.LoadAsync(stream, "json", CreateReaderSettings(), ct).ConfigureAwait(false);
                stream.Position = 0;
                raw = await JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The OpenAPI reader accepted an empty JSON document.");
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var pattern = exception is RegexMatchTimeoutException timeout ? $" (pattern '{timeout.Pattern}')" : string.Empty;
            errors.Add("document", $"the reader failed — {exception.GetType().Name}: {exception.Message}{pattern}");
            errors.ThrowIfAny();
            throw;
        }

        var diagnostic = result.Diagnostic ?? throw new InvalidOperationException("The OpenAPI reader returned no diagnostic information.");

        // The library only warns about a reference that leads nowhere or in a circle, and nothing after this reads its warnings.
        foreach (var problem in diagnostic.Errors.Concat(diagnostic.Warnings))
        {
            errors.Add(string.IsNullOrEmpty(problem.Pointer) ? "document" : problem.Pointer, problem.Message);
        }

        if (diagnostic.SpecificationVersion is not OpenApiSpecVersion.OpenApi3_1)
        {
            var declaredVersion = raw["openapi"]?.GetValue<string>() ?? diagnostic.SpecificationVersion.ToString();
            errors.Add("document", $"OpenAPI specification version '{declaredVersion}' is not supported; expected 3.1.");
        }

        errors.ThrowIfAny();
        var document = result.Document
                       ?? throw new InvalidOperationException("The OpenAPI reader returned no document without a diagnostic error.");

        return new LoadedSpec(document, raw);
    }

    /// <summary>The reader settings every load uses: the stream stays open for the raw re-parse, and the library's default validation rule set is used.</summary>
    internal static OpenApiReaderSettings CreateReaderSettings() =>
        new()
        {
            LeaveStreamOpen = true,
        };
}
