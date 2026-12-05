using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TEC.Core.Responses;

namespace TEC.Cqrs.AspNetCore.Internal;

/// <summary>
/// Escrita das respostas HTTP do pacote, no formato configurado (<see cref="CqrsAspNetCoreOptions.ErrorFormat"/>). É o
/// único ponto que escreve corpo: resultados, exception handler e idempotência passam por aqui.
/// </summary>
internal static class HttpResponseWriter
{
    public const string JsonContentType = "application/json; charset=utf-8";
    public const string ProblemContentType = "application/problem+json";

    /// <summary>Formato das respostas desta requisição; sem o <c>AddAspNetCore</c> no container, o padrão (problem+json).</summary>
    public static HttpErrorFormat GetFormat(HttpContext httpContext) =>
        httpContext.RequestServices?.GetService<CqrsAspNetCoreOptions>()?.ErrorFormat ?? HttpErrorFormat.ProblemDetails;

    public static bool IsApiResponse(HttpContext httpContext) => GetFormat(httpContext) == HttpErrorFormat.ApiResponse;

    /// <summary>Relógio do container (<see cref="TimeProvider"/>), para <c>Timestamp</c> determinístico em testes.</summary>
    public static TimeProvider Clock(HttpContext httpContext) =>
        httpContext.RequestServices?.GetService<TimeProvider>() ?? TimeProvider.System;

    public static string TraceId(HttpContext httpContext) => Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;

    /// <summary>Falha já mapeada (status, mensagem e erros expostos) no formato configurado.</summary>
    public static Task WriteFailureAsync(HttpContext httpContext, ApiResponse failure)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(failure);

        if (IsApiResponse(httpContext))
        {
            var envelope = failure with { Timestamp = Clock(httpContext).GetUtcNow(), TraceId = failure.TraceId ?? TraceId(httpContext) };
            return WriteEnvelopeAsync(httpContext, envelope, location: null, locationRejected: false);
        }

        var problem = ProblemFactory.Create(failure, httpContext);
        var typeInfo = ApiResponseJson.GetTypeInfo(ApiResponseJson.Resolve(httpContext), typeof(ProblemResponse));
        return WriteBytesAsync(httpContext, failure.StatusCode, ProblemContentType,
            JsonSerializer.SerializeToUtf8Bytes(problem, typeInfo), location: null, locationRejected: false);
    }

    /// <summary>Envelope <see cref="ApiResponse"/> (formato <see cref="HttpErrorFormat.ApiResponse"/>), serializado pelo tipo real.</summary>
    public static Task WriteEnvelopeAsync(HttpContext httpContext, ApiResponse envelope, string? location, bool locationRejected)
    {
        var typeInfo = ApiResponseJson.GetTypeInfo(ApiResponseJson.Resolve(httpContext), envelope.GetType());
        return WriteBytesAsync(httpContext, envelope.StatusCode, JsonContentType,
            JsonSerializer.SerializeToUtf8Bytes(envelope, typeInfo), location, locationRejected);
    }

    /// <summary>Valor de sucesso direto no corpo (formato <see cref="HttpErrorFormat.ProblemDetails"/>), pelo tipo declarado.</summary>
    public static Task WriteValueAsync(HttpContext httpContext, int statusCode, object? value, Type type, string? location,
        bool locationRejected)
    {
        var typeInfo = ApiResponseJson.GetTypeInfo(ApiResponseJson.Resolve(httpContext), type);
        return WriteBytesAsync(httpContext, statusCode, JsonContentType, JsonSerializer.SerializeToUtf8Bytes(value, typeInfo),
            location, locationRejected);
    }

    // Serializa antes e escreve sem o RequestAborted: a operação já foi executada (ex.: command confirmado), e cancelar
    // a escrita só truncaria o corpo e lançaria OperationCanceledException para os middlewares acima (a idempotência
    // liberaria a chave e a repetição executaria de novo). Com a conexão já encerrada, o servidor descarta a escrita.
    private static Task WriteBytesAsync(HttpContext httpContext, int statusCode, string contentType, byte[] body, string? location,
        bool locationRejected)
    {
        httpContext.Response.StatusCode = statusCode;
        if (location is not null)
            httpContext.Response.Headers.Location = location;
        else if (locationRejected && httpContext.RequestServices?.GetService<ILoggerFactory>() is { } loggerFactory)
            AspNetCoreLog.InvalidLocation(loggerFactory.CreateLogger(AspNetCoreLog.Category));

        httpContext.Response.ContentType = contentType;
        return httpContext.Response.Body.WriteAsync(body, CancellationToken.None).AsTask();
    }
}

/// <summary>Monta o <see cref="ProblemResponse"/> a partir da falha já mapeada pelo <see cref="ApiResponse"/> do TEC.Core.</summary>
internal static class ProblemFactory
{
    public static ProblemResponse Create(ApiResponse failure, HttpContext httpContext)
    {
        int status = failure.StatusCode;
        string path = httpContext.Request.PathBase.Add(httpContext.Request.Path).Value ?? "";
        string instance = path.Length > 0 ? path : "/";
        string traceId = HttpResponseWriter.TraceId(httpContext);

        // Falhas internas (500, 502): nada além do genérico (a mensagem, o código e os erros ficam só nos logs)
        if (status >= StatusCodes.Status500InternalServerError)
            return new ProblemResponse { Title = Title(status), Status = status, Instance = instance, TraceId = traceId };

        var first = failure.Errors.Count > 0 ? failure.Errors[0] : null;
        return new ProblemResponse
        {
            Type = first is null ? "about:blank" : TypeUri(first.Code),
            Title = Title(status),
            Status = status,
            Detail = first?.Message ?? failure.Message,
            Instance = instance,
            Codigo = first?.Code,
            Erros = failure.Errors.Count == 0
                ? null
                : [.. failure.Errors.Select(e => new ProblemError(e.Code, e.Message, e.Field))],
            TraceId = traceId
        };
    }

    /// <summary><c>urn:tec:problema:</c> + código em minúsculas sem acentos; qualquer caractere fora de a-z e 0-9 vira hífen (sem repetir nem nas pontas).</summary>
    internal static string TypeUri(string? code)
    {
        var slug = new StringBuilder(code?.Length ?? 0);
        // Acentos viram a letra base por tabela própria: string.Normalize não decompõe sem ICU
        // (InvariantGlobalization), e o resultado precisa ser o mesmo em qualquer host.
        foreach (char c in code ?? "")
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue; // marca de combinação solta (texto já decomposto)

            char lower = LetraBase(char.ToLowerInvariant(c));
            if (char.IsAsciiLetterOrDigit(lower))
                slug.Append(lower);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }

        if (slug.Length > 0 && slug[^1] == '-')
            slug.Length--;

        return slug.Length == 0 ? "about:blank" : "urn:tec:problema:" + slug;
    }

    /// <summary>Letra base das minúsculas latinas acentuadas (Latin-1 e Latin Extended-A usuais); as demais ficam como estão.</summary>
    private static char LetraBase(char c) => c switch
    {
        'á' or 'à' or 'â' or 'ã' or 'ä' or 'å' or 'ā' or 'ă' or 'ą' => 'a',
        'é' or 'è' or 'ê' or 'ë' or 'ē' or 'ė' or 'ę' or 'ě' => 'e',
        'í' or 'ì' or 'î' or 'ï' or 'ī' or 'į' => 'i',
        'ó' or 'ò' or 'ô' or 'õ' or 'ö' or 'ø' or 'ō' or 'ő' => 'o',
        'ú' or 'ù' or 'û' or 'ü' or 'ū' or 'ů' or 'ű' or 'ų' => 'u',
        'ç' or 'ć' or 'č' => 'c',
        'ñ' or 'ń' or 'ň' => 'n',
        'ý' or 'ÿ' => 'y',
        'š' or 'ś' => 's',
        'ž' or 'ź' or 'ż' => 'z',
        _ => c
    };

    /// <summary>Título curto e fixo por status (cada <c>ErrorType</c> tem um status próprio).</summary>
    internal static string Title(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "Requisição inválida",
        StatusCodes.Status401Unauthorized => "Não autenticado",
        StatusCodes.Status403Forbidden => "Acesso negado",
        StatusCodes.Status404NotFound => "Recurso não encontrado",
        StatusCodes.Status408RequestTimeout => "Tempo da requisição esgotado",
        StatusCodes.Status409Conflict => "Conflito",
        StatusCodes.Status412PreconditionFailed => "Precondição falhou",
        StatusCodes.Status413PayloadTooLarge => "Corpo da requisição grande demais",
        StatusCodes.Status415UnsupportedMediaType => "Tipo de conteúdo não suportado",
        StatusCodes.Status422UnprocessableEntity => "Regra de negócio violada",
        StatusCodes.Status428PreconditionRequired => "Precondição obrigatória",
        StatusCodes.Status429TooManyRequests => "Muitas requisições",
        StatusCodes.Status431RequestHeaderFieldsTooLarge => "Cabeçalhos da requisição grandes demais",
        StatusCodes.Status502BadGateway => "Serviço externo indisponível",
        >= 500 => "Erro interno",
        _ => "Requisição inválida"
    };
}
