using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService(
    IDbContextFactory<AIThreadDbContext> dbFactory,
    BusinessMemoryStore store,
    LongMemoryStore longStore,
    ICodeStructureService structure,
    ILogger<BusinessRuleService> logger) : IBusinessRuleService
{
    private const int PageSize = 50;
}
