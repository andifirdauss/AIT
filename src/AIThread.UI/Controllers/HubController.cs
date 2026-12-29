using Microsoft.AspNetCore.Mvc;

namespace AIThread.UI.Controllers;

public class HubController : Controller
{
    public IActionResult Index() => View();
}
