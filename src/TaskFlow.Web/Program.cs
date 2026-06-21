using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.UI;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

var builder = WebApplication.CreateBuilder(args);

// Tenant allow-list: the Entra tenant ids (tid) allowed to sign in, read from the
// "AllowedTenants" array in appsettings.json. Simple and fast for a handful of known
// orgs (no per-sign-in database call). Swap for a datastore when self-service
// onboarding is added.
var allowedTenants = new HashSet<string>(
    builder.Configuration.GetSection("AllowedTenants").Get<string[]>() ?? [],
    StringComparer.OrdinalIgnoreCase);

// --- Authentication: Entra ID (multi-tenant) via OpenID Connect ---
// Reads the "AzureAd" section of appsettings.json. With "TenantId": "organizations"
// this is a MULTI-TENANT app: users from ANY Entra tenant can sign in.
builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"));

// Use the pure authorization-code flow (response_type=code). The web app redeems
// the code for tokens on the back channel using its client secret. This avoids the
// implicit/hybrid flow that returns an id_token in the browser (AADSTS700054) and is
// the recommended, most secure flow for confidential (server-side) web apps.
builder.Services.Configure<OpenIdConnectOptions>(
    OpenIdConnectDefaults.AuthenticationScheme,
    options =>
    {
        options.ResponseType = OpenIdConnectResponseType.Code;

        // Allow-list check: only users from a tenant in "AllowedTenants" may sign in.
        // We chain *after* Microsoft.Identity.Web's own OnTokenValidated handler so its
        // internal setup still runs, then validate the incoming tenant id (tid claim).
        var priorOnTokenValidated = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = async context =>
        {
            if (priorOnTokenValidated is not null)
            {
                await priorOnTokenValidated(context);
            }

            var tid = context.Principal?.FindFirst(ClaimConstants.Tid)?.Value
                      ?? context.Principal?.FindFirst(ClaimConstants.TenantId)?.Value;

            if (tid is null || !allowedTenants.Contains(tid))
            {
                // Surface the rejected tenant id so an admin can add it to "AllowedTenants".
                var logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILogger<Program>>();
                logger.LogWarning("Sign-in blocked: tenant {TenantId} is not in AllowedTenants.", tid);

                // Stop the sign-in: no auth cookie is issued, send them to a friendly page
                // that echoes the tid so it can be copied into config.
                context.HandleResponse();
                context.Response.Redirect($"/Home/NotOnboarded?tenant={Uri.EscapeDataString(tid ?? "unknown")}");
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
