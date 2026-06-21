using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Web.Models;

namespace TaskFlow.Web.Controllers;

public class HomeController : Controller
{
    public IActionResult Index()
    {
        return View();
    }

    // [Authorize] forces sign-in. Unauthenticated users are redirected to Entra.
    // After sign-in, the user's claims (tid, oid, name, roles...) are available on User.
    [Authorize]
    public IActionResult Dashboard()
    {
        return View();
    }

    public IActionResult Privacy()
    {
        return View();
    }

    // Shown when a user authenticates successfully with Entra but their tenant (tid)
    // is not in the AllowedTenants list. Anonymous so the rejected user can see it.
    // The tenant id is echoed back so an admin can copy it into config.
    [AllowAnonymous]
    public IActionResult NotOnboarded(string? tenant)
    {
        ViewData["TenantId"] = tenant;
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
