namespace Turian.Engine.Core;

/// <summary>
/// AMOject serializer
/// </summary>
public static class Serializer
{
    // A node level takes two JSON levels, so the default of 64 stops at 31 nested nodes and imported models go deeper.
    internal const int MaxDepth = 512;

    static JsonSerializerOptions? _jsonOptions;
    static readonly Lock OptionsGate = new();

    /// <summary>
    /// Default options for (de)serializing Objects
    /// </summary>
    /// <remarks>
    /// The options are published only once fully built. Callers come from several threads — the UI,
    /// the asset watcher, and the play-mode scene copy — and a half-initialised instance would be
    /// missing its converters.
    /// </remarks>
    public static JsonSerializerOptions JsonOptions
    {
        get
        {
            var options = _jsonOptions;
            if (options is not null)
            {
                return options;
            }

            lock (OptionsGate)
            {
                if (_jsonOptions is not null)
                {
                    return _jsonOptions;
                }

                options = new JsonSerializerOptions
                {
                    IgnoreReadOnlyProperties = true,
                    IncludeFields = true,
                    WriteIndented = true,
                    MaxDepth = MaxDepth,
                };

                GeneratedJson.Register(new ComponentJsonConverter());
                GeneratedJson.RegisterCollection<ComponentCollection, Component>();
                GeneratedJson.RegisterCollection<NodeCollection, Node>();
                GeneratedJson.RegisterCollection<List<Component>, Component>();
                ObjectReferences.RegisterCollections<Component>();

                options.Converters.Add(new ComponentJsonConverter());
                options.Converters.Add(new Color32JsonConverter());
                options.TypeInfoResolver = GeneratedJson.CreateResolver(options);

                if (JsonSerializer.IsReflectionEnabledByDefault)
                {
                    AddDynamicConverters(options);
                }

                _jsonOptions = options;
                return options;
            }
        }
    }

    static void AddDynamicConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new AssetReferenceJsonConverterFactory());

        var amObjectType = typeof(IdObject);
        var derivedTypes = AppDomain.CurrentDomain.GetAssemblies()
            .Where(static a => !CollectibleAssemblies.IsReleased(a) && !BrokenAssemblies.IsBroken(a))
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch
                {
                    return [];
                }
            })
            .Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters && t.IsSubclassOf(amObjectType));

        foreach (var derivedType in derivedTypes)
        {
            var converterType = typeof(ObjectJsonSerializer<>).MakeGenericType(derivedType);
            try
            {
                if (Activator.CreateInstance(converterType) is JsonConverter converterInstance)
                {
                    options.Converters.Add(converterInstance);
                }
            }
            catch (Exception ex) when (BrokenAssemblies.IsLoadFailure(ex))
            {
                // A type whose assembly cannot initialize has no converter; the assembly is skipped from now on.
                BrokenAssemblies.Mark(derivedType.Assembly, ex, Log.Logger);
            }
        }

        options.Converters.Add(new ObjectJsonSerializerFactory());

    }

    /// <summary>
    /// Reset the default options for (de)serializing Objects when the UserCode is reloaded.
    /// Also re-scans loaded assemblies in <see cref="TypeRegistry"/> so newly compiled
    /// user types become resolvable by their stable <see cref="TypeIdAttribute"/> ids.
    /// </summary>
    public static void ResetOptions()
    {
        ClearOptions();
        TypeRegistry.Reset();
    }

    /// <summary>Drops the default options, and the converters and type metadata they cache, until next use.</summary>
    internal static void ClearOptions()
    {
        lock (OptionsGate)
        {
            _jsonOptions = null;
        }
    }

    /// <summary>
    /// Load the Object content from the given path
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="absolutePath"></param>
    /// <returns></returns>
    public static T? Load<T>(string absolutePath)
    {
        var json = File.ReadAllText(absolutePath);
        return LoadData<T>(json);
    }

    /// <summary>
    /// Load the Object content from the given json
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="data"></param>
    /// <returns></returns>
    public static T? LoadData<T>(string data) => LoadData<T>(data, loader: null);

    /// <summary>
    /// Deserializes a scene using the selected asset loader for direct DataAsset references.
    /// Without a loader, unresolved DataAsset ids remain pending until explicitly resolved.
    /// </summary>
    public static T? LoadData<T>(string data, IAssetLoader? loader) =>
        ObjectReferences.DeserializeWithLoader(loader, () => JsonSerializer.Deserialize(data,
            (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)JsonOptions.GetTypeInfo(typeof(T))));

    /// <summary>Parses serialized content, however deeply <see cref="Serialize{T}"/> nested it, into editable JSON.</summary>
    /// <param name="json">The serialized content.</param>
    public static JsonNode? ParseNode(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth });

    /// <summary>
    /// Save the Object content to the given path
    /// </summary>
    /// <param name="absolutePath"></param>
    /// <param name="value"></param>
    /// <typeparam name="T"></typeparam>
    public static void Save<T>(string absolutePath, T value)
    {
        File.WriteAllText(absolutePath, Serialize(value));
    }

    /// <summary>
    /// Saves the specified object to a file asynchronously.
    /// </summary>
    public static async Task SaveAsync<T>(string absolutePath, T value)
    {
        await File.WriteAllTextAsync(absolutePath, Serialize(value));
    }

    /// <summary>
    /// Serialize the Object content to a json string
    /// </summary>
    /// <param name="value"></param>
    /// <typeparam name="T"></typeparam>
    /// <returns></returns>
    public static string Serialize<T>(T value) //where T : IdObject
    {
        return JsonSerializer.Serialize(value,
            (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)JsonOptions.GetTypeInfo(typeof(T)));
    }
}
