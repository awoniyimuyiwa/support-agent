using Application.BackgroundJobs;
using Application.Contracts.BackgroundJobs;
using Application.Extensions;
using Domain.Shared.BackgroundJobs;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace Application.UnitTests;

public class ServiceCollectionExtensionsTests
{
    [Fact]
    public void AddApplicationServices_AddsJobHandlers()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddApplicationServices();

        // Assert
        Assert.Contains(services, d => d.ServiceType == typeof(IBackgroundJobRunner) && d.Lifetime == ServiceLifetime.Transient);
        Assert.Contains(services, d => d.ServiceType == typeof(IBackgroundJobTypeRegistry) && d.Lifetime == ServiceLifetime.Singleton);

        // Verify every Enum value has exactly one Scoped keyed registration
        foreach (var jobType in Enum.GetValues<BackgroundJobType>())
        {
            var descriptor = services.Single(
                d => d.IsKeyedService
                     && d.ServiceType == typeof(IBackgroundJobHandler)
                     && Equals(d.ServiceKey, jobType));

            Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
            Assert.NotNull(descriptor.KeyedImplementationType);
            Assert.True(typeof(IBackgroundJobHandler).IsAssignableFrom(descriptor.KeyedImplementationType));
        }

        // Verify every concrete IBackgroundJobHandler in Application.dll has the attribute and is registered
        var applicationAssembly = typeof(DependencyInjection).Assembly;
        var handlerTypes = applicationAssembly.GetTypes()
            .Where(t => typeof(IBackgroundJobHandler).IsAssignableFrom(t)
                        && t.IsClass
                        && !t.IsAbstract
                        && !t.IsGenericType);

        foreach (var type in handlerTypes)
        {
            Assert.True(type.IsDefined(typeof(BackgroundJobHandlerAttribute)),
                $"Handler '{type.Name}' is missing the [BackgroundJobHandler] attribute.");

            var isRegistered = services.Any(x =>
                x.IsKeyedService &&
                x.ServiceType == typeof(IBackgroundJobHandler) &&
                x.KeyedImplementationType == type &&
                x.ServiceKey != null);

            Assert.True(isRegistered,
                $"Handler '{type.Name}' was found in assembly but is not registered as a Keyed Service.");
        }
    }
}
