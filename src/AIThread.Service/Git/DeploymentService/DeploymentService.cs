using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Git;

// CI/CD reports are independent of Git presence, the working wiki and AIT's build/test results.
public sealed partial class DeploymentService(
    IDbContextFactory<AIThreadDbContext> dbFactory,
    LongMemoryStore longStore,
    ISecretGuard secrets,
    ILogger<DeploymentService> logger) : IDeploymentService
{
    private const int Recent = 10;
    private const string Deployed = "deployed";
    private const string Failed = "failed";
    private const string RolledBack = "rolled_back";
    private const string Unknown = "# Deployment evidence\nDeployment unknown: no accessible registered environment. Git refs and builds do not establish a deployment.";
}
