using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Features.Connections;

// Only portable, non-secret settings belong in workspace documents. Credentials have no YAML representation.
internal sealed record ConnectionSpec(string Name, string Provider, string Project, string? CloudId = null, string? Organization = null)
{
    public ConnectionSpec() : this("", "", "") { }
}

internal sealed record ConnectionDefinition(string Kind, string Id, ConnectionSpec Spec)
{
    public ConnectionDefinition() : this("", "", null!) { }

    private static DeserializerBuilder Builder() => new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).WithDuplicateKeyChecking();
    internal static readonly IDeserializer Reader = Builder().WithEnforceNullability().Build();
    internal static readonly IDeserializer DraftReader = Builder().Build();
    internal static readonly ISerializer Writer = new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithQuotingNecessaryStrings().ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();

    internal static ConnectionDefinition Parse(string yaml)
    {
        var value = ReadDocument(yaml, Reader);
        value.Validate();
        return value;
    }

    // An unfinished YAML scalar such as "name:" is null. The form represents it as an empty input.
    internal static ConnectionDefinition ParseDraft(string yaml)
    {
        var value = ReadDocument(yaml, DraftReader);
        var spec = value.Spec;
        ConnectionProviders.Get(spec.Provider).CheckFields(spec);
        return value with { Id = value.Id ?? "", Spec = spec with { Name = spec.Name ?? "", Project = spec.Project ?? "" } };
    }

    private static ConnectionDefinition ReadDocument(string yaml, IDeserializer reader)
    {
        try
        {
            if (WorkspaceResources.Split(yaml).Length != 1) throw new InvalidDataException("Enter one Connection document.");
            var value = reader.Deserialize<ConnectionDefinition>(yaml);
            if (value?.Kind != "Connection" || value.Spec == null) throw new InvalidDataException("Expected kind Connection with a spec.");
            return value;
        }
        catch (YamlException) { throw new InvalidDataException("Invalid Connection YAML. Check the fields and keep credentials out of YAML."); }
    }

    internal static ConnectionDefinition[] ValidateAll(IEnumerable<WorkspaceResources.Source> documents)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = documents.Select(d => d.Read(Parse)).ToArray();
        foreach (var item in items)
            if (!ids.Add(item.Id)) throw new InvalidDataException("Duplicate connection ID in this workspace.");
        return items;
    }

    internal void Validate()
    {
        if (Kind != "Connection" || Spec == null || !Regex.IsMatch(Id ?? "", @"\A[a-z][a-z0-9_-]{0,62}\z"))
            throw new InvalidDataException("Use a lowercase connection ID starting with a letter, up to 63 letters, digits, - or _.");
        if (string.IsNullOrWhiteSpace(Spec.Name) || Spec.Name.Length > 90 || Spec.Name.Any(char.IsControl))
            throw new InvalidDataException("Enter a short connection name.");
        ConnectionProviders.Get(Spec.Provider).Validate(Spec);
    }
}
