using MASS4.Graph;
using MASS4.StableIdentity;
using Turian.Editor.Core;

namespace Turian.BuildInsights.Studio;

sealed class AssetDependencyNeighborhood
{
    static readonly StableId AssetTypeId = StableId.Parse("86a607d1-61cf-4673-b4a0-bd11a6e038a1");
    static readonly StableId ReferenceTypeId = StableId.Parse("86a607d1-61cf-4673-b4a0-bd11a6e038a2");
    static readonly StableId InputKey = StableId.Parse("86a607d1-61cf-4673-b4a0-bd11a6e038a3");
    static readonly StableId OutputKey = StableId.Parse("86a607d1-61cf-4673-b4a0-bd11a6e038a4");

    readonly GraphDocument graph;

    internal AssetDependencyNeighborhood(BuildManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var reference = new PortType(ReferenceTypeId, "Asset reference");
        var assetType = new NodeType(AssetTypeId, "Asset",
        [
            new(InputKey, "Dependents", PortDirection.Input, ReferenceTypeId, PortMultiplicity.Multiple),
            new(OutputKey, "Dependencies", PortDirection.Output, ReferenceTypeId, PortMultiplicity.Multiple),
        ]);
        var registry = new GraphTypeRegistry();
        registry.PortTypes.Register(reference);
        registry.NodeTypes.Register(assetType);
        graph = new GraphDocument(registry);

        var nodes = new Dictionary<Guid, AddNodeCommand>();
        foreach (var asset in manifest.Assets)
        {
            if (asset.Id != Guid.Empty && !nodes.ContainsKey(asset.Id))
            {
                nodes.Add(asset.Id, new AddNodeCommand(assetType, nodeId: new ElementId(asset.Id)));
            }
        }

        var commands = new List<IGraphCommand>(nodes.Values);
        var edges = new HashSet<(Guid Source, Guid Target)>();
        foreach (var asset in manifest.Assets)
        {
            if (!nodes.TryGetValue(asset.Id, out var source))
            {
                continue;
            }
            foreach (var dependency in asset.DirectDependencies)
            {
                if (nodes.TryGetValue(dependency, out var target) && edges.Add((asset.Id, dependency)))
                {
                    commands.Add(new ConnectCommand(source.PortId(OutputKey), target.PortId(InputKey)));
                }
            }
        }

        if (commands.Count > 0)
        {
            var result = new GraphEditor(graph).Execute(new CompositeCommand("Build asset graph", commands));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join("; ", result.Diagnostics));
            }
        }
    }

    internal IReadOnlyList<Guid> Find(Guid id, bool up, int depth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        if (id == Guid.Empty || !graph.TryGetNode(new ElementId(id), out _))
        {
            return [];
        }

        var result = new List<Guid>();
        var seen = new HashSet<Guid> { id };
        var frontier = new Queue<(Guid Id, int Distance)>();
        frontier.Enqueue((id, 0));
        while (frontier.TryDequeue(out var current))
        {
            if (current.Distance >= depth)
            {
                continue;
            }

            var node = graph.GetNode(new ElementId(current.Id));
            var port = node.GetPort(up ? InputKey : OutputKey);
            var neighbors = graph.GetEdges(port.Id)
                .Select(edge => graph.GetPort(up ? edge.Source : edge.Target).NodeId.Value)
                .Order();
            foreach (var neighbor in neighbors)
            {
                if (seen.Add(neighbor))
                {
                    result.Add(neighbor);
                    frontier.Enqueue((neighbor, current.Distance + 1));
                }
            }
        }
        return result;
    }
}
