using Microsoft.Extensions.DependencyInjection;
using TaRge25Shop.Core.ServiceInterface;
using TaRge25Shop.ApplicationServices.Services;
using TaRge25Shop.Data;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;


namespace TaRge25Shop.RealEstateTest
{
    public abstract class TestBase 
    {
        protected IServiceProvider ServiceProvider { get; set; }

        //Testbase constructor
        protected TestBase()
        {
            var services = new ServiceCollection();
            SetupServices(services);
            ServiceProvider = services.BuildServiceProvider();
        }

        public virtual void SetupServices(IServiceCollection services)
        {
            // Add your service registrations here
            services.AddScoped<IRealEstateServices, RealEstateServices>();
            // Add other services as needed
            services.AddDbContext<TaRge25ShopContext>(x =>
            {
                x.UseInMemoryDatabase("TEST");
                x.ConfigureWarnings(b => b.Ignore(InMemoryEventId.TransactionIgnoredWarning));
            });
        }

    }
}
