using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskCatalog(IDbContextFactory<AIThreadDbContext> dbFactory, ILogger<MyTaskCatalog> logger) : IMyTaskCatalog
{
    private sealed record RegisteredProject(Guid Id, string Name, string Path);
    private sealed record Entry(RegisteredProject Project, string Root, string Key, string Repository, string Subpath);
}
