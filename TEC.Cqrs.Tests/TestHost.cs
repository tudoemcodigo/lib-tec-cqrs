using Microsoft.Extensions.DependencyInjection;
using TEC.Cqrs.AspNetCore;
using TEC.Cqrs.DependencyInjection;
using TEC.Cqrs.FluentValidation;
using TEC.Cqrs.Persistence;
using TEC.Cqrs.Tests.Fakes;

namespace TEC.Cqrs.Tests;

/// <summary>Monta o container como um consumidor faria (varrendo o assembly de testes, com os três pacotes).</summary>
internal static class TestHost
{
    public static ServiceProvider Build(Action<CqrsOptions>? configure = null, bool withUnitOfWork = false,
        Action<IServiceCollection>? services = null, Action<CqrsFluentValidationOptions>? validation = null,
        HttpErrorFormat errorFormat = HttpErrorFormat.ProblemDetails)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddScoped<CallLog>();

        if (withUnitOfWork)
        {
            collection.AddScoped<FakeUnitOfWork>();
            collection.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<FakeUnitOfWork>());
        }

        collection
            .AddTecCqrs(options =>
            {
                options.RegisterServicesFromAssemblyContaining<CallLog>();
                configure?.Invoke(options);
            })
            .AddFluentValidation(options =>
            {
                options.RegisterValidatorsFromAssemblyContaining<CallLog>();
                validation?.Invoke(options);
            })
            .AddAspNetCore(http => http.ErrorFormat = errorFormat);

        services?.Invoke(collection);

        return collection.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}

/// <summary>Containers mínimos para executar resultados HTTP no formato escolhido (sem o pipeline do mediator).</summary>
internal static class HttpFormats
{
    public static ServiceProvider Build(HttpErrorFormat format, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new CqrsAspNetCoreOptions { ErrorFormat = format });
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public static ServiceProvider ApiResponse { get; } = Build(HttpErrorFormat.ApiResponse);

    public static ServiceProvider ProblemDetails { get; } = Build(HttpErrorFormat.ProblemDetails);
}
