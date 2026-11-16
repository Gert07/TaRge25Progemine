using TaRge25Shop.Core.ServiceInterface;
using TaRge25Shop.ApplicationServices.Services;
using TaRge25Shop.Data;
using Microsoft.EntityFrameworkCore;
using TaRge25Shop.Core.Domain;
using Microsoft.AspNetCore.Identity;


namespace TaRge25Shop
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Add services to the container.
            builder.Services.AddControllersWithViews();
            builder.Services.AddDbContext<TaRge25ShopContext>(options =>
                options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));
            builder.Services.AddScoped<ISpaceshipServices, SpaceshipServices>();
            builder.Services.AddScoped<IFileServices, FileServices>();
            builder.Services.AddScoped<IRealEstateServices, RealEstateServices>();
            builder.Services.AddScoped<IKindergardenServices, KindergardenServices>();
            builder.Services.AddScoped<IEmailServices, EmailServices>();
            builder.Services.AddHttpClient<IChuckNorrisServices, ChuckNorrisServices>();
            builder.Services.AddHttpClient<ICocktailServices, CocktailServices>(client =>
                client.Timeout = TimeSpan.FromSeconds(15));

            builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
                .AddEntityFrameworkStores<TaRge25ShopContext>()
                .AddDefaultTokenProviders();

            var app = builder.Build();

            // Configure the HTTP request pipeline.
            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Home/Error");
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            app.UseHttpsRedirection();
            // Uploaded images are created at runtime, outside the static asset manifest.
            app.UseStaticFiles();
            app.UseRouting();

            app.UseAuthentication();
            app.UseAuthorization();

            app.MapStaticAssets();
            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}")
                .WithStaticAssets();

            app.Run();
        }
    }
}
