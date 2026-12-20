using System.Collections.Generic;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Tenants;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Login;

/// <summary>The page's database: only what the modules it installs keep (the mail queue, the settings, the job runs). The page itself keeps nothing in it.</summary>
internal sealed class LoginContext(DbContextOptions<LoginContext> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, tenant, catalog, models);
