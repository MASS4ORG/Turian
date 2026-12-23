namespace Gaya.TextEditor.Tests;

/// <summary>Resolves singletons from a service collection, which needs no package beyond the abstractions.</summary>
public sealed class MiniProvider(IServiceCollection services) : IServiceProvider
{
    readonly Dictionary<ServiceDescriptor, object> singletons = [];

    public object? GetService(Type serviceType)
    {
        if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            var element = serviceType.GetGenericArguments()[0];
            var all = services.Where(descriptor => descriptor.ServiceType == element).Select(Create).ToArray();
            var array = Array.CreateInstance(element, all.Length);
            all.CopyTo(array, 0);
            return array;
        }

        var found = services.LastOrDefault(descriptor => descriptor.ServiceType == serviceType);
        return found is null ? null : Create(found);
    }

    object Create(ServiceDescriptor descriptor)
    {
        if (singletons.TryGetValue(descriptor, out var existing))
        {
            return existing;
        }

        var instance = descriptor.ImplementationInstance
                       ?? descriptor.ImplementationFactory?.Invoke(this)
                       ?? Construct(descriptor.ImplementationType!);
        singletons[descriptor] = instance;
        return instance;
    }

    object Construct(Type type)
    {
        var constructor = type.GetConstructors().OrderByDescending(candidate => candidate.GetParameters().Length)
            .First();
        var arguments = constructor.GetParameters().Select(parameter =>
            GetService(parameter.ParameterType)
            ?? (parameter.HasDefaultValue ? parameter.DefaultValue : throw new InvalidOperationException(
                $"No service for {parameter.ParameterType}."))).ToArray();
        return constructor.Invoke(arguments);
    }
}
