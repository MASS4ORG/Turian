namespace Turian.Editor.Core;

/// <summary>Binds copied worker values to typed Inspector fields and sends edits back to the worker.</summary>
public static class PlayRuntimeForms
{
    static readonly InspectorSourceCatalog Bindings = new();

    /// <summary>Builds the node and component sections for one runtime snapshot.</summary>
    public static FormModel Build(PlayRuntimeNode node, Action<Guid?, string, string> edit)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(edit);
        var name = Field(node, nameof(Node.Name), "Name", typeof(string), node.Name, null, edit);
        var active = Field(node, nameof(Node.IsActive), "Active", typeof(bool), node.IsActive, null, edit);
        List<FormSection> sections =
        [
            new(node.Name, node, [name, .. Fields(node, node.Properties, typeof(Node), null, edit)])
            {
                EnabledField = active,
            },
        ];
        foreach (var component in node.Components)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(component.Type))
                .FirstOrDefault(candidate => typeof(Component).IsAssignableFrom(candidate));
            var title = type?.Name ?? component.Type.Split('.', '+')[^1];
            sections.Add(new FormSection(title, component, Fields(component, component.Properties, type, component.Id, edit))
            {
                EnabledField = Field(component, nameof(Component.IsActive), "Active", typeof(bool),
                    component.IsActive, component.Id, edit),
            });
        }
        return new FormModel(node, sections);
    }

    static IReadOnlyList<FormField> Fields(object target, IReadOnlyList<PlayRuntimeProperty> properties, Type? owner,
        Guid? componentId, Action<Guid?, string, string> edit)
    {
        List<FormField> fields = [];
        var members = owner?.GetProperties();
        foreach (var property in properties.DistinctBy(value => value.Name))
        {
            var member = members?.FirstOrDefault(candidate => candidate.Name == property.Name);
            var label = member is not null ? MemberMetadata.For(member).Label : property.Name;
            var type = member?.PropertyType.IsEnum == true && member.PropertyType.Name == property.Type
                ? member.PropertyType
                : PlayRuntimeState.ValueTypes.FirstOrDefault(candidate => candidate.Name == property.Type);
            if (type is null || property.JsonValue == "null" && type.IsValueType)
            {
                fields.Add(FormField.Display(label, target, () => property.JsonValue));
                continue;
            }

            if (type == typeof(Guid))
            {
                type = typeof(string);
            }
            var value = JsonSerializer.Deserialize(property.JsonValue, type, Serializer.JsonOptions);
            fields.Add(Field(target, property.Name, label, type, value, componentId, property.Editable ? edit : null));
        }
        return fields;
    }

    static FormField Field(object target, string member, string label, Type type, object? value, Guid? componentId,
        Action<Guid?, string, string>? edit)
    {
        var property = new InspectorProperty(member, label, type, () => value,
            next => edit?.Invoke(componentId, member, JsonSerializer.Serialize(next, type, Serializer.JsonOptions)))
        {
            IsReadOnly = edit is null,
        };
        return new InspectorPropertyBinding(property, target, Bindings).Field(label);
    }
}
