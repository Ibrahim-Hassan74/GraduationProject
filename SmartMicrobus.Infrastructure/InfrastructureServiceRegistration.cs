using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Repository;

namespace SmartMicrobus.Infrastructure
{
    public static class InfrastructureServiceRegistration
    {
        public static IServiceCollection ConfigureInfrastructure(this IServiceCollection services)
        {
            services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<ITripReviewRepository, TripReviewRepository>();

            return services;
        }
    }
}
