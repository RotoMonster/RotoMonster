using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RotoMonster.Core;
using RotoMonster.Core.Services;
using RotoMonster.Data;
using Newtonsoft.Json.Serialization;
using RotoMonsterUI;

namespace RotoMonster
{
    public class Startup
    {
        public Startup(IConfiguration config)
        {
            Configuration = config;
        }

        public IConfiguration Configuration { get; }

        // This method gets called by the runtime. Use this method to add services to the container.
        public void ConfigureServices(IServiceCollection services)
        {
            string sport = Configuration["sport"].ToUpper();
            RotoMonster.Core.SiteBrand.Sport = sport;

            services.AddDbContextPool<RMDBContext>(options =>
            {
                options.UseSqlServer(
                    Configuration.GetConnectionString("RotoMonsterDb").Replace("{sport}", sport),
                    x => x.MigrationsAssembly("RotoMonster." + sport + ".Migrations"));
                // options.EnableSensitiveDataLogging(true);
                // options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            }
            );

            services.AddDbContext<RMSharedDbContext>(options =>
                options.UseSqlServer(
                    Configuration.GetConnectionString("RotoMonsterSharedDb"),
                    x => x.MigrationsAssembly("RotoMonster")));

            services.AddDefaultIdentity<ApplicationUser>(options =>
                options.SignIn.RequireConfirmedAccount =
                    Configuration.GetValue<bool>("RequireConfirmedAccount", true))
                .AddRoles<IdentityRole>()
                .AddEntityFrameworkStores<RMSharedDbContext>();

            services.Configure<IISServerOptions>(options =>
            {
                options.AutomaticAuthentication = false;
            });

            services.Configure<IdentityOptions>(options =>
            {
                options.Password.RequireDigit = false;
                options.Password.RequiredLength = 1;
                options.Password.RequireLowercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = false;
                options.User.AllowedUserNameCharacters += " !~$#'&";
            });

            services.Configure<CookiePolicyOptions>(options =>
            {
                options.CheckConsentNeeded = context => false;
                options.MinimumSameSitePolicy = SameSiteMode.None;
                options.ConsentCookie.Name = "RotoMonsterConsent" + sport.ToUpper();
            });

            services.ConfigureApplicationCookie(options =>
            {
                options.Cookie.Name = "RotoMonster" + sport.ToUpper();
                options.ExpireTimeSpan = TimeSpan.FromDays(30);
                options.SlidingExpiration = true;
            });

            var keysPath = Configuration["DataProtection:KeysPath"];
            if (string.IsNullOrWhiteSpace(keysPath))
            {
                var baseDir = OperatingSystem.IsWindows()
                    ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                keysPath = System.IO.Path.Combine(baseDir, "RotoMonster", "keys");
            }
            keysPath = System.IO.Path.Combine(keysPath, sport);
            System.IO.Directory.CreateDirectory(keysPath);
            services.AddDataProtection()
                .SetApplicationName("RotoMonster" + sport)
                .PersistKeysToFileSystem(new System.IO.DirectoryInfo(keysPath));

            services.Configure<CookieTempDataProviderOptions>(options => options.Cookie.Name = "RotoMonsterTempData" + sport.ToUpper());

            //services.AddAntiforgery(options =>
            //{
            //    options.Cookie.Name = options.Cookie.Name.Replace("AspNetCore", "RotoMonster" + sport.ToUpper());
            //});

            services.AddScoped<IRMData, RMSqlData>();
            services.AddScoped<IRMSharedData, RMSharedSqlData>();
            services.AddSingleton(Configuration.GetSection("ZohoDesk").Get<RotoMonsterExternalAPIs.Client.Services.Zoho.ZohoDeskOptions>() ?? new RotoMonsterExternalAPIs.Client.Services.Zoho.ZohoDeskOptions());
            services.AddSingleton(sp => new RotoMonsterExternalAPIs.Client.Services.Zoho.ZohoDeskClient(sp.GetRequiredService<RotoMonsterExternalAPIs.Client.Services.Zoho.ZohoDeskOptions>()));
            services.AddScoped<SupportService>();
            services.AddScoped<RotoMonster.Data.UserSettingsService>();
            services.AddScoped<AdminTaskService>();
            services.AddScoped<IAdminTaskAction, PostInjuryAction>();
            services.AddScoped<IAdminTaskAction, PostLineupAction>();
            services.AddMemoryCache();
            services.AddSingleton<RotoMonster.Services.TwitterFeedService>();
            services.AddRazorPages();
            services.AddControllers();
            services.AddHttpContextAccessor();
            services.AddTransient<IEmailSender, EmailSender>(i =>
                new EmailSender(
                    Configuration["EmailSender:From"],
                    Configuration["EmailSender:Host"],
                    Configuration.GetValue<int>("EmailSender:Port"),
                    Configuration.GetValue<bool>("EmailSender:EnableSSL"),
                    Configuration["EmailSender:UserName"],
                    Configuration["EmailSender:Password"]
                ));
            // RotoMonsterUI links to Basketball Monster by default.
            // Built from RootPath - this is a raw string, so UsePathBase does
            // not reach it, and it is the link in Ken's example.
            string uiRootPath = GetRootPath();
            RotoMonsterUIUrls.PlayerUrl = id => $"{uiRootPath}/Players?playerId={id}";

        }

        /// <summary>
        /// The folder the site is served from, e.g. "/mlb" when it sits under
        /// rotomonster.com/mlb. "/" and "" both mean the site root.
        /// </summary>
        private string GetRootPath()
        {
            string root = (Configuration["RootPath"] ?? "").Trim();

            if (root.Length == 0 || root == "/")
                return "";

            if (!root.StartsWith("/"))
                root = "/" + root;

            return root.TrimEnd('/');
        }

        // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
        public void Configure(IApplicationBuilder app, IWebHostEnvironment env, IServiceProvider services)
        {
            var forwarded = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions
            {
                ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto
            };
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            app.UseForwardedHeaders(forwarded);

            // Before everything else, so static files, routing and every
            // generated url all see it.
            string rootPath = GetRootPath();
            if (rootPath.Length > 0)
                app.UsePathBase(rootPath);

            var uiAccessor = services.GetService<IHttpContextAccessor>();
            RotoMonsterUIUrls.PlayerUrl = id => (uiAccessor?.HttpContext?.Request.PathBase.Value ?? rootPath).TrimEnd('/') + "/Players?playerId=" + id;

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }
            else
            {
                app.UseExceptionHandler("/Error");
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            app.Use(async (context, next) =>
            {
                try
                {
                    if (env.IsDevelopment() && context.Request.Path.Equals("/error-test", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Test error from /error-test");
                    await next();
                }
                catch (Exception ex)
                {
                    try
                    {
                        using var scope = context.RequestServices.CreateScope();
                        var tasks = scope.ServiceProvider.GetRequiredService<AdminTaskService>();
                        var path = context.Request.Path.Value ?? "";
                        var frame = (ex.StackTrace ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("RotoMonster")) ?? "";
                        var text = "Site error on " + path + ": " + ex.GetType().Name + ": " + ex.Message + (frame.Length > 0 ? " | " + frame : "");
                        var key = "site-error|" + path + "|" + ex.GetType().Name + "|" + ex.Message;
                        var url = (context.Request.PathBase.Value ?? "") + path + context.Request.QueryString.Value;
                        tasks.Add(new AdminTask
                        {
                            Text = text.Length > 1000 ? text.Substring(0, 1000) : text,
                            Source = "SiteError",
                            IsAdminOnly = true,
                            DedupeKey = key.Length > 200 ? key.Substring(0, 200) : key,
                            Url = url.Length > 500 ? url.Substring(0, 500) : url,
                            UrlText = "Open page"
                        });
                    }
                    catch { }
                    throw;
                }
            });

            app.UseHttpsRedirection();
            app.UseStaticFiles();
            app.UseRouting();

            app.Use(async (context, next) =>
            {
                RotoMonster.Core.Game.DisplayZoneId = ((RotoMonster.Data.UserSettingsService)context.RequestServices.GetService(typeof(RotoMonster.Data.UserSettingsService))).Get("rm_tz");
                await next();
            });
            app.UseCookiePolicy();

            app.UseAuthentication();
            app.UseAuthorization();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapRazorPages();
                endpoints.MapControllers();
            });

            // CreateUserRoles(services).Wait();
        }

        private async Task CreateUserRoles(IServiceProvider serviceProvider)
        {
            var RoleManager = serviceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var UserManager = serviceProvider.GetRequiredService<UserManager<ApplicationUser>>();

            IdentityResult roleResult;
            //Adding Admin Role
            var roleCheck = await RoleManager.RoleExistsAsync("Admin");
            if (!roleCheck)
            {
                //create the roles and seed them to the database
                roleResult = await RoleManager.CreateAsync(new IdentityRole("Admin"));
            }
            //Assign Admin role to the main User here we have given our newly registered 
            //login id for Admin management
            ApplicationUser user = await UserManager.FindByEmailAsync("kenslight@gmail.com");
            
            var User = new ApplicationUser();
            await UserManager.AddToRoleAsync(user, "Admin");
        }

    }
}
