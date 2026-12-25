using System.Text.Json.Serialization;

namespace Gaya.TextEditor.Protocol.Tests;

public sealed class RecordShapeTests
{
    static readonly JsonSerializerContext[] Contexts = [LspJsonContext.Default, DapJsonContext.Default];

    static object? Make(Type type, int depth)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            return "x";
        }
        if (type == typeof(bool))
        {
            return true;
        }
        if (type == typeof(int))
        {
            return 1;
        }
        if (type == typeof(JsonElement))
        {
            return JsonDocument.Parse("{}").RootElement;
        }
        if (type == typeof(JsonObject))
        {
            return new JsonObject();
        }
        if (type.IsEnum)
        {
            return Enum.GetValues(type).GetValue(0);
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() is var generic && (generic == typeof(List<>) || generic == typeof(Dictionary<,>)))
        {
            return Activator.CreateInstance(type);
        }
        if (type.IsAbstract || depth > 3)
        {
            return null;
        }
        var constructor = type.GetConstructors().OrderByDescending(candidate => candidate.GetParameters().Length).First();
        return constructor.Invoke([.. constructor.GetParameters().Select(parameter => Make(parameter.ParameterType, depth + 1))]);
    }

    static IEnumerable<Type> ProtocolRecords() => typeof(JsonRpcConnection).Assembly.GetExportedTypes()
        .Where(static type => !type.IsAbstract && (type.GetMethod("<Clone>$") is not null || type == typeof(ServerCapabilities) || type == typeof(DapCapabilities)));

    [Fact]
    public void EveryProtocolRecordBuildsAndSurvivesARoundTripThroughItsContext()
    {
        var roundTripped = 0;
        foreach (var type in ProtocolRecords())
        {
            var instance = Make(type, 0);
            Assert.NotNull(instance);
            var info = Contexts.Select(context => context.GetTypeInfo(type)).FirstOrDefault(found => found is not null);
            if (info is null)
            {
                continue;
            }
            var json = JsonSerializer.Serialize(instance, info);
            var again = JsonSerializer.Serialize(JsonSerializer.Deserialize(json, info), info);
            Assert.Equal(json, again);
            roundTripped++;
        }
        Assert.True(roundTripped > 80, $"only {roundTripped} types round-tripped");
    }

    [Fact]
    public void TheProtocolNamesCoverTheMethodsTheEditorUses()
    {
        string[] methods =
        [
            LspMethods.Initialize, LspMethods.Initialized, LspMethods.Shutdown, LspMethods.Exit, LspMethods.DidOpen, LspMethods.DidChange,
            LspMethods.Completion, LspMethods.Hover, LspMethods.Definition, LspMethods.Rename, LspMethods.CodeAction, LspMethods.SemanticTokensFull,
        ];
        Assert.All(methods, static method => Assert.False(string.IsNullOrWhiteSpace(method)));
        Assert.Equal(methods.Length, methods.Distinct().Count());
        Assert.Equal("stackTrace", DapCommands.StackTrace);
        Assert.Equal("stopped", DapEventNames.Stopped);
    }
}
