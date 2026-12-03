using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace Api.Options;

public class ConfigureCookieAuthenticationOptions(
    IOptions<SecurityOptions> securityOptions,
    ITicketStore sessionStore)
    : IPostConfigureOptions<CookieAuthenticationOptions>
{
    public void PostConfigure(
        string? name,
        CookieAuthenticationOptions options)
    {
        options.Cookie.Name = Contracts.Constants.AuthCookieName;

        options.Cookie.Path = "/";

        // Forces Secure = true (HTTPS
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

        // Lax Permits safe cross-site deep links (bookmarks, email notifications) to attach the session cookie on entry.
        options.Cookie.SameSite = SameSiteMode.Strict; 

        options.ExpireTimeSpan = securityOptions.Value.CookieTimeout;

        options.SessionStore = sessionStore;

        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api")
                || context.Request.Path.StartsWithSegments("/hubs"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };

        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api")
                || context.Request.Path.StartsWithSegments("/hubs"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };

        // Fires when the user explicitly logs out or the session is invalidated.
        options.Events.OnSigningOut = context =>
        {
            // Manually delete the JS-readable token
            context.HttpContext.Response.Cookies.Delete(Contracts.Constants.AntiforgeryJSReadableCookieName);

            // Manually delete the internal Antiforgery cookie 
            // (Don't trust the framework to do it 'automatically' with __Host- prefixes)
            context.HttpContext.Response.Cookies.Delete(
                Constants.AntiforgeryCookieName,
                new CookieOptions
                {
                    HttpOnly = true,
                    Path = "/",
                    Secure = true
                });

            return Task.CompletedTask;
        };
    }
}

