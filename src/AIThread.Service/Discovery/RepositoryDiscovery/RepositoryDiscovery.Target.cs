using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private static Entry? Target(State state, Choice choice) => choice.Target is Guid id && state.Entries.TryGetValue(id, out var entry)
        && entry.Owner.Key == choice.Key && Eq.Equals(entry.Owner.Root, choice.Root) ? entry : null;
}
