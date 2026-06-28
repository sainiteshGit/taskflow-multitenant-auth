using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.Resource;
using TaskFlow.Web.Models;

namespace TaskFlow.Web.Controllers;

public class HomeController : Controller
{
    public IActionResult Index()
    {
        return View();
    }

    // [Authorize] forces sign-in. [RequiredScope] additionally requires that the user's
    // access token carries the "access_as_user" scope — defence in depth on top of the
    // sign-in-time check in Program.cs. The scope name is read from AzureAd:Scopes.
    [Authorize]
    [RequiredScope(RequiredScopesConfigurationKey = "AzureAd:Scopes")]
    public IActionResult Dashboard()
    {
        return View();
    }

    // Admin-only page. Requires the elevated "tasks.admin" scope on the access token.
    // A normal user (who only has access_as_user) signs in fine but gets 403 here —
    // that's the whole point of having two scopes.
    [Authorize]
    [RequiredScope(RequiredScopesConfigurationKey = "AzureAd:AdminScope")]
    public IActionResult Admin()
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
