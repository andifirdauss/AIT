using Microsoft.AspNetCore.Mvc;

namespace AIThread.UI.Controllers;

public sealed class KnowledgeInboxController : Controller
{
    public IActionResult Index() => View();
}
