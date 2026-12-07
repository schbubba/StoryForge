using System.Globalization;
using System.Text;
using StoryForge.Core.Common;

namespace StoryForge.Core.Artifacts;

/// <summary>
/// In-memory lineage graph for one project: every artifact version is a node and
/// every produced-from relationship is a child-to-parent edge.
/// </summary>
/// <remarks>
/// The graph rejects duplicate nodes, edges that join different projects,
/// missing endpoints, a same-family edge to an equal or newer version, and
/// cycles. Adding an identical edge twice is idempotent, so replaying a load or
/// a backfill cannot duplicate lineage.
/// </remarks>
public sealed class ArtifactGraph
{
    private readonly Dictionary<ArtifactRef, ArtifactNode> _nodes = new();
    private readonly List<ArtifactEdge> _edges = new();
    private readonly Dictionary<ArtifactRef, List<ArtifactEdge>> _inputs = new();

    /// <summary>Creates an empty graph for one project.</summary>
    public ArtifactGraph(string projectId)
    {
        ProjectId = SlugId.Validate(projectId, nameof(projectId), "Project id");
    }

    public string ProjectId { get; }

    /// <summary>
    /// A detached copy with the same nodes, edges and revision. A caller can
    /// mutate the copy and keep the original unchanged when the build fails.
    /// </summary>
    public ArtifactGraph Clone()
    {
        var clone = new ArtifactGraph(ProjectId);
        foreach (var node in _nodes.Values)
        {
            clone.AddNode(node);
        }

        foreach (var edge in _edges)
        {
            clone.AddEdge(edge);
        }

        return clone;
    }

    /// <summary>Every node, in insertion order.</summary>
    public IReadOnlyCollection<ArtifactNode> Nodes => _nodes.Values;

    /// <summary>Every recorded edge, in insertion order.</summary>
    public IReadOnlyList<ArtifactEdge> Edges => _edges;

    /// <summary>Adds a validated node to the graph.</summary>
    /// <exception cref="ArgumentException">
    /// The node belongs to another project or its reference is already recorded.
    /// </exception>
    public void AddNode(ArtifactNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (!string.Equals(node.ProjectId, ProjectId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Node '{node.Ref}' belongs to project '{node.ProjectId}', not '{ProjectId}'.",
                nameof(node));
        }

        if (_nodes.ContainsKey(node.Ref))
        {
            throw new ArgumentException(
                $"Artifact '{node.Ref}' is already recorded.", nameof(node));
        }

        _nodes.Add(node.Ref, node);
        _inputs[node.Ref] = new List<ArtifactEdge>();
    }

    /// <summary>
    /// Records that <paramref name="edge"/>'s child was produced from its parent.
    /// An identical edge is ignored; a conflicting role is rejected.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// An endpoint is missing or in another project, the role conflicts with an
    /// existing edge, the input is not older than the child in the same family,
    /// or the edge would create a cycle.
    /// </exception>
    public void AddEdge(ArtifactEdge edge)
    {
        ArgumentNullException.ThrowIfNull(edge);

        if (!string.Equals(edge.ProjectId, ProjectId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Edge '{edge.Child}' belongs to project '{edge.ProjectId}', not '{ProjectId}'.",
                nameof(edge));
        }

        if (!_nodes.ContainsKey(edge.Child))
        {
            throw new ArgumentException(
                $"Child artifact '{edge.Child}' is not recorded.", nameof(edge));
        }

        if (!_nodes.ContainsKey(edge.Parent))
        {
            throw new ArgumentException(
                $"Parent artifact '{edge.Parent}' is not recorded.", nameof(edge));
        }

        var existing = _edges.FirstOrDefault(
            candidate => candidate.Child == edge.Child && candidate.Parent == edge.Parent);
        if (existing is not null)
        {
            if (string.Equals(existing.Role, edge.Role, StringComparison.Ordinal))
            {
                return;
            }

            throw new ArgumentException(
                $"'{edge.Child}' already has '{edge.Parent}' as a {existing.Role} input.",
                nameof(edge));
        }

        if (string.Equals(edge.Child.ArtifactId, edge.Parent.ArtifactId, StringComparison.Ordinal)
            && edge.Parent.Version >= edge.Child.Version)
        {
            throw new ArgumentException(
                $"'{edge.Parent}' must be older than '{edge.Child}' in the same family.",
                nameof(edge));
        }

        if (IsAncestor(edge.Parent, edge.Child))
        {
            throw new ArgumentException(
                $"Adding '{edge.Parent}' as an input of '{edge.Child}' would create a cycle.",
                nameof(edge));
        }

        _edges.Add(edge);
        _inputs[edge.Child].Add(edge);
    }

    /// <summary>Gets one node, or throws when it is not recorded.</summary>
    public ArtifactNode GetNode(ArtifactRef artifactRef)
    {
        var reference = ArtifactNode.RequireRef(artifactRef, nameof(artifactRef));
        return _nodes.TryGetValue(reference, out var node)
            ? node
            : throw new ArgumentException(
                $"Artifact '{reference}' is not recorded.", nameof(artifactRef));
    }

    /// <summary>
    /// Replaces one node's review status without changing its identity, content
    /// hash or edges. A revision decision updates status on the immutable version.
    /// </summary>
    public ArtifactNode SetStatus(ArtifactRef artifactRef, string status)
    {
        var reference = ArtifactNode.RequireRef(artifactRef, nameof(artifactRef));
        var current = GetNode(reference);
        var updated = current with { Status = ArtifactStatus.Validate(status) };
        _nodes[reference] = updated;
        return updated;
    }

    /// <summary>Tries to get one node.</summary>
    public bool TryGetNode(ArtifactRef artifactRef, out ArtifactNode? node)
    {
        if (artifactRef.ArtifactId is null)
        {
            node = null;
            return false;
        }

        return _nodes.TryGetValue(artifactRef, out node);
    }

    /// <summary>Every recorded version of one artifact, oldest first.</summary>
    public IReadOnlyList<ArtifactNode> Versions(string artifactId)
    {
        var id = ArtifactIds.Validate(artifactId, nameof(artifactId));

        return _nodes.Values
            .Where(node => string.Equals(node.Ref.ArtifactId, id, StringComparison.Ordinal))
            .OrderBy(node => node.Ref.Version)
            .ToArray();
    }

    /// <summary>The newest recorded version of one artifact, or <see langword="null"/>.</summary>
    public ArtifactNode? Head(string artifactId)
    {
        var versions = Versions(artifactId);
        return versions.Count == 0 ? null : versions[^1];
    }

    /// <summary>One summary per artifact family, ordered by artifact id.</summary>
    public IReadOnlyList<ArtifactFamilySummary> Families()
    {
        return _nodes.Values
            .GroupBy(node => node.Ref.ArtifactId, StringComparer.Ordinal)
            .Select(group =>
            {
                var versions = group.OrderBy(node => node.Ref.Version).ToArray();
                var head = versions[^1];
                return new ArtifactFamilySummary(
                    group.Key,
                    head.Ref,
                    versions.Length,
                    head.ArtifactType,
                    head.EpisodeId);
            })
            .OrderBy(family => family.ArtifactId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// A canonical hash of every stored node and edge. Two graphs with the same
    /// persisted rows have the same revision, regardless of insertion order.
    /// </summary>
    public string Revision()
    {
        var builder = new StringBuilder();
        builder.Append("project\t").Append(ProjectId).Append('\n');

        foreach (var node in _nodes.Values
            .OrderBy(node => node.Ref.ArtifactId, StringComparer.Ordinal)
            .ThenBy(node => node.Ref.Version))
        {
            builder.Append("node\t")
                .Append(node.Ref.ArtifactId).Append('\t')
                .Append(node.Ref.Version.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(node.ArtifactType).Append('\t')
                .Append(node.Status).Append('\t')
                .Append(node.EpisodeId ?? string.Empty).Append('\t')
                .Append(node.RecordId ?? string.Empty).Append('\t')
                .Append(node.ContentHash ?? string.Empty).Append('\t')
                .Append(node.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
                .Append('\n');
        }

        foreach (var edge in _edges
            .OrderBy(edge => edge.Child.ArtifactId, StringComparer.Ordinal)
            .ThenBy(edge => edge.Child.Version)
            .ThenBy(edge => edge.Parent.ArtifactId, StringComparer.Ordinal)
            .ThenBy(edge => edge.Parent.Version)
            .ThenBy(edge => edge.Role, StringComparer.Ordinal))
        {
            builder.Append("edge\t")
                .Append(edge.Child.ArtifactId).Append('\t')
                .Append(edge.Child.Version.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(edge.Parent.ArtifactId).Append('\t')
                .Append(edge.Parent.Version.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(edge.Role).Append('\n');
        }

        return ArtifactContentHash.OfText(builder.ToString());
    }

    /// <summary>Direct inputs of one artifact, in insertion order.</summary>
    public IReadOnlyList<ArtifactEdge> Inputs(ArtifactRef artifactRef)
    {
        var reference = ArtifactNode.RequireRef(artifactRef, nameof(artifactRef));
        if (!_inputs.TryGetValue(reference, out var inputs))
        {
            throw new ArgumentException(
                $"Artifact '{reference}' is not recorded.", nameof(artifactRef));
        }

        return inputs.ToArray();
    }

    /// <summary>
    /// Traces an artifact back through its inputs, including the artifact
    /// itself, in parents-first order with each version once.
    /// </summary>
    /// <param name="artifactRef">Version to trace.</param>
    /// <param name="includeContext">
    /// Whether to follow context inputs as well as primary ones. Context is
    /// followed by default so an attached brief is not lost from a trace.
    /// </param>
    public IReadOnlyList<ArtifactNode> Trace(
        ArtifactRef artifactRef,
        bool includeContext = true)
    {
        var target = ArtifactNode.RequireRef(artifactRef, nameof(artifactRef));
        _ = GetNode(target);

        var ordered = new List<ArtifactNode>();
        var visited = new HashSet<ArtifactRef>();

        Visit(target);
        return ordered;

        void Visit(ArtifactRef current)
        {
            if (!visited.Add(current))
            {
                return;
            }

            foreach (var input in OrderedInputs(current, includeContext))
            {
                Visit(input.Parent);
            }

            ordered.Add(_nodes[current]);
        }
    }

    private bool IsAncestor(ArtifactRef candidateAncestor, ArtifactRef candidateDescendant)
    {
        var visited = new HashSet<ArtifactRef>();
        var pending = new Stack<ArtifactRef>();
        pending.Push(candidateAncestor);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current == candidateDescendant)
            {
                return true;
            }

            foreach (var input in _inputs[current])
            {
                pending.Push(input.Parent);
            }
        }

        return false;
    }

    private IEnumerable<ArtifactEdge> OrderedInputs(ArtifactRef artifactRef, bool includeContext)
    {
        return _inputs[artifactRef]
            .Where(edge => includeContext
                || string.Equals(edge.Role, ArtifactEdgeRole.Primary, StringComparison.Ordinal))
            .OrderBy(edge => string.Equals(
                    edge.Role, ArtifactEdgeRole.Primary, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(edge => edge.Parent.ArtifactId, StringComparer.Ordinal)
            .ThenBy(edge => edge.Parent.Version);
    }
}
