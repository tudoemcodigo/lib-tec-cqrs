using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TEC.Core.Common.Results;
using TEC.Core.Responses;

namespace TEC.Cqrs.AspNetCore.Internal;

/// <summary>
/// Metadados OpenAPI (tipos de resposta e status) dos resultados HTTP do TEC.Cqrs. O formato descrito é o de
/// <see cref="CqrsAspNetCoreOptions.ErrorFormat"/>, lido do container da aplicação (<see cref="EndpointBuilder.ApplicationServices"/>)
/// quando o endpoint é construído; sem o <c>AddAspNetCore</c>, o padrão (<see cref="HttpErrorFormat.ProblemDetails"/>).
/// </summary>
internal static class HttpResultMetadata
{
    private static readonly string[] JsonContentTypes = ["application/json"];
    private static readonly string[] ProblemContentTypes = [HttpResponseWriter.ProblemContentType];

    /// <summary>Status possíveis de falha: os de cada <see cref="ErrorType"/>.</summary>
    internal static readonly int[] FailureStatusCodes =
        [.. Enum.GetValues<ErrorType>().Select(t => t.ToHttpStatusCode()).Distinct().Order()];

    /// <summary>Corpo de sucesso por formato: status e tipo (<c>null</c> = sem corpo).</summary>
    public readonly record struct Success(int StatusCode, Type? Type);

    public static void Populate(EndpointBuilder builder, Success problemDetails, Success apiResponse)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (GetFormat(builder) == HttpErrorFormat.ApiResponse)
        {
            builder.Metadata.Add(new ResponseTypeMetadata(apiResponse.StatusCode, apiResponse.Type, JsonContentTypes));
            foreach (int statusCode in FailureStatusCodes)
                builder.Metadata.Add(new ResponseTypeMetadata(statusCode, typeof(ApiResponse), JsonContentTypes));
            return;
        }

        builder.Metadata.Add(new ResponseTypeMetadata(problemDetails.StatusCode, problemDetails.Type,
            problemDetails.Type is null ? [] : JsonContentTypes));
        foreach (int statusCode in FailureStatusCodes)
            builder.Metadata.Add(new ResponseTypeMetadata(statusCode, typeof(ProblemResponse), ProblemContentTypes));
    }

    private static HttpErrorFormat GetFormat(EndpointBuilder builder)
    {
        try
        {
            return builder.ApplicationServices?.GetService<CqrsAspNetCoreOptions>()?.ErrorFormat ?? HttpErrorFormat.ProblemDetails;
        }
        catch (NotImplementedException)
        {
            // EndpointBuilder próprio, sem container: o padrão
            return HttpErrorFormat.ProblemDetails;
        }
    }

    private sealed class ResponseTypeMetadata(int statusCode, Type? type, IEnumerable<string> contentTypes) : IProducesResponseTypeMetadata
    {
        public Type? Type { get; } = type;

        public int StatusCode { get; } = statusCode;

        public IEnumerable<string> ContentTypes { get; } = contentTypes;
    }
}
