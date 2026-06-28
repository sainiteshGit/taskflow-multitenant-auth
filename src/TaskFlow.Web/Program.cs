using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.UI;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

var builder = WebApplication.CreateBuilder(args);

// Tenant allow-list (Week 3): the Entra tenant ids (tid) allowed to sign in,
// read from "AllowedTenants" in appsettings.json. Simple and fast for a handful
// of known orgs (no per-sign-in DB call). Swap for a datastore when self-service
// onboarding is added.
var allowedTenants = new HashSet<string>(
    builder.Configuration.GetSection("AllowedTenants").Get<string[]>() ?? [],
    StringComparer.OrdinalIgnoreCase);

// Scopes the web app REQUESTS at sign-in (asks Entra for an access token covering
// them). The user/admin may or may not consent to each.
// Format: api://{client-id}/{scope-name}
var requestedScopes = builder.Configuration.GetSection("DownstreamScopes").Get<string[]>()
    ?? throw new InvalidOperationException("DownstreamScopes is required.");

// Subset that MUST be present in the issued access token, or sign-in is rejected.
// Anything in requestedScopes but NOT here is "nice to have" (e.g. Task.Write).
var requiredLoginScopes = builder.Configuration.GetSection("RequiredLoginScopes").Get<string[]>()
    ?? throw new InvalidOperationException("RequiredLoginScopes is required.");
var requiredLoginScopeNames = requiredLoginScopes
    .Select(s => s.Split('/').Last())
    .ToArray();

// --- Authentication: Entra ID (multi-tenant) via OpenID Connect ---
// Reads the "AzureAd" section of appsettings.json. With "TenantId": "organizations"
// this is a MULTI-TENANT app: users from ANY Entra tenant can sign in.
builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"))
    // EnableTokenAcquisitionToCallDownstreamApi makes Microsoft.Identity.Web exchange
    // the authorization code for BOTH an ID token and an access token for the given
    // scope(s). Without this, only an ID token is issued and there is no `scp` claim
    // to check.
    .EnableTokenAcquisitionToCallDownstreamApi(requestedScopes)
    .AddInMemoryTokenCaches();

// Switch to authorization-code flow (recommended for confidential server-side web apps)
// AND enforce two checks at sign-in:
//   1. Tenant allow-list: reject tenants not listed in "AllowedTenants".
//   2. Scope-based login check: reject if required scopes are missing from `scp`.
builder.Services.Configure<OpenIdConnectOptions>(
    OpenIdConnectDefaults.AuthenticationScheme,
    options =>
    {
        options.ResponseType = OpenIdConnectResponseType.Code;

        // Always show the account picker so a cached personal MSA session on
        // login.microsoftonline.com cannot be silently selected for a tenant-specific
        // endpoint (which yields a misleading AADSTS500208 error).
        options.Prompt = "select_account";

        // Ask for every scope on the outbound /authorize request (required + optional).
        foreach (var s in requestedScopes)
        {
            if (!options.Scope.Contains(s)) options.Scope.Add(s);
        }

        var priorOnTokenValidated = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = async context =>
        {
            if (priorOnTokenValidated is not null)
            {
                await priorOnTokenValidated(context);
            }

            // --- 1) Tenant allow-list check ---
            var tid = context.Principal?.FindFirst(ClaimConstants.Tid)?.Value
                      ?? context.Principal?.FindFirst(ClaimConstants.TenantId)?.Value;

            if (tid is null || !allowedTenants.Contains(tid))
            {
                var logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILogger<Program>>();
                logger.LogWarning(
                    "Sign-in blocked: tenant {TenantId} is not in AllowedTenants.", tid);

                // Stop the sign-in: no auth cookie is issued, redirect to a friendly
                // page that echoes the tid so an admin can add it to config.
                context.HandleResponse();
                context.Response.Redirect(
                    $"/Home/NotOnboarded?tenant={Uri.EscapeDataString(tid ?? "unknown")}");
                return;
            }

            // --- 2) Scope-based login check ---
            // ID token is validated and tenant is allowed. Now acquire the access token
            // (Microsoft.Identity.Web has already redeemed the code) and inspect `scp`.
            var tokenAcquisition = context.HttpContext.RequestServices
                .GetRequiredService<ITokenAcquisition>();

            string accessToken;
            try
            {
                // Ask only for the REQUIRED scopes here — if the user didn't consent
                // to the optional admin scope, we still want sign-in to succeed.
                accessToken = await tokenAcquisition.GetAccessTokenForUserAsync(
                    requiredLoginScopes, user: context.Principal);
            }
            catch (Exception ex)
            {
                context.Fail(
                    $"Could not acquire access token for required scope(s): {ex.Message}");
                return;
            }

            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);
            var scp = jwt.Claims.FirstOrDefault(c => c.Type == "scp")?.Value ?? string.Empty;
            var grantedScopes = scp.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            var missing = requiredLoginScopeNames.Except(grantedScopes).ToArray();
            if (missing.Length > 0)
            {
                context.Fail(
                    $"Sign-in rejected: required scope(s) not granted: {string.Join(", ", missing)}.");
                return;
            }

            // Stash the granted scopes on the principal so views/controllers can show
            // which scopes the user actually has (useful for "you can/can't see admin").
            if (context.Principal?.Identity is System.Security.Claims.ClaimsIdentity identity)
            {
                foreach (var s in grantedScopes)
                    identity.AddClaim(new System.Security.Claims.Claim("granted_scp", s));
            }
        };
    });

// Add services to the container.
builder.Services.AddControllersWithViews();

// Razor Pages + Microsoft Identity UI provides the /MicrosoftIdentity/Account
// sign-in and sign-out endpoints used by the login button.
builder.Services.AddRazorPages()
    .AddMicrosoftIdentityUI();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Required for the Microsoft Identity UI sign-in/sign-out pages.
app.MapRazorPages();


app.Run();
