using AIThread.Data.Memory;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge(LongMemoryStore memory, ISecretGuard secrets, TimeProvider clock) : ISharedKnowledge
{
}
