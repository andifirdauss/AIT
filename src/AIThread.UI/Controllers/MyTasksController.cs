using Microsoft.AspNetCore.Mvc;

namespace AIThread.UI.Controllers;

public sealed class MyTasksController : Controller
{
    [HttpGet("/MyTasks")]
    public IActionResult Index() => View();

    [HttpGet("/Basic/MyTasks")]
    public IActionResult Basic() => View();
}
