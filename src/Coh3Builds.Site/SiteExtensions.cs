using System.Reflection;
using System.Runtime.Loader;

namespace Coh3Builds.Site;

/// <summary>
/// An optional server module, built elsewhere and copied into <c>Private/extensions</c> at deploy time (like
/// <c>Private/tournament.js</c>): the site runs the same without it. It maps its own endpoints and keeps its data in the
/// <see cref="IDocumentStore"/>. The site's own code never depends on what a module does.
/// </summary>
public interface ISiteExtension
{
    void Map(SiteExtensionHost host);
}

/// <summary>What the site hands a module: the app to map endpoints on, the logged-in account, accounts by username and
/// a document store. Rate limit policies ("writes", "auth"...) are the site's, by name.</summary>
public sealed class SiteExtensionHost(WebApplication app, IDocumentStore documents, IBuildStore store,
    Func<HttpContext, Account?> me, TournamentAccess tournament)
{
    public WebApplication App => app;
    public IDocumentStore Documents => documents;
    public ILogger Logger => app.Logger;

    /// <summary>The account of the request's session, or null.</summary>
    public Account? Me(HttpContext context) => me(context);

    /// <summary>An account by username (any case), without its password hash.</summary>
    public Account? FindAccount(string username) => store.FindAccount(username)?.Account;

    public Account? GetAccount(string id) => store.GetAccount(id);

    /// <summary>Every account's username and CoH3 nickname (both already public), ordered by username, at most
    /// <paramref name="limit"/>; never the email.</summary>
    public IReadOnlyList<AccountName> ListAccountNames(int limit = 1000) => store.ListAccountNames(limit);

    /// <summary>Whether the account is listed in Site:TournamentUsers.</summary>
    public bool IsTournamentUser(Account account) => tournament.IsListed(account);

    /// <summary>Lets more accounts than Site:TournamentUsers open the tournament page (e.g. the ones invited to a match).</summary>
    public void AllowTournament(Func<Account, bool> rule) => tournament.AlsoAllow(rule);
}

public static class SiteExtensions
{
    /// <summary>
    /// Loads every assembly in <paramref name="folder"/> and runs each <see cref="ISiteExtension"/> in it. Loaded into the
    /// default context, so a module shares the site's types. A module that fails is logged and skipped: the site still starts.
    /// Returns the names of the modules that ran.
    /// </summary>
    public static IReadOnlyList<string> Load(string folder, SiteExtensionHost host)
    {
        var loaded = new List<string>();
        if (!Directory.Exists(folder))
            return loaded;
        foreach (var file in Directory.EnumerateFiles(folder, "*.dll").Order())
        {
            Assembly assembly;
            try
            {
                assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file));
            }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException)
            {
                continue; // a dependency of a module, or not .NET at all
            }
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                host.Logger.LogError(e, "Extension {File} could not be loaded.", Path.GetFileName(file));
                continue;
            }
            foreach (var type in types.Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ISiteExtension).IsAssignableFrom(t)))
            {
                try
                {
                    ((ISiteExtension)Activator.CreateInstance(type)!).Map(host);
                    loaded.Add(type.FullName ?? type.Name);
                }
                catch (Exception e)
                {
                    host.Logger.LogError(e, "Extension {Type} failed to start.", type.FullName);
                }
            }
        }
        if (loaded.Count > 0)
            host.Logger.LogInformation("Extensions loaded: {Extensions}.", string.Join(", ", loaded));
        return loaded;
    }
}
