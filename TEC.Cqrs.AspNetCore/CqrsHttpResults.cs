using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using TEC.Core.Common.Results;
using TEC.Core.Responses;
using TEC.Core.Responses.Pagination;
using TEC.Cqrs.AspNetCore.Internal;

namespace TEC.Cqrs.AspNetCore;

/// <summary>
/// Base das respostas HTTP criadas pelos métodos de <see cref="ResultHttpExtensions"/>. Funciona em Minimal APIs
/// (<see cref="IResult"/>) e em Controllers (<see cref="IActionResult"/>).
/// </summary>
/// <remarks>
/// <para>O formato do corpo é decidido na execução, por <see cref="CqrsAspNetCoreOptions.ErrorFormat"/>
/// (<see cref="HttpErrorFormat.ProblemDetails"/> por padrão). O status e os erros da falha são os mesmos nos dois formatos;
/// erros internos (500/502) nunca expõem mensagem ou detalhes.</para>
/// </remarks>
public abstract class CqrsHttpResult : IResult, IActionResult, IStatusCodeHttpResult
{
    // Mapeado uma vez: StatusCode e ExecuteAsync usam o mesmo mapeamento do ApiResponse.FromResult
    // (ex.: um erro interno em qualquer posição da lista vira 500, não o status do primeiro erro)
    private readonly ApiResponse? _failure;

    internal CqrsHttpResult(Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _failure = result.IsSuccess ? null : ApiResponse.FromResult(result);
    }

    internal CqrsHttpResult(ApiResponse failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        _failure = failure;
    }

    /// <summary>Indica se a operação foi bem-sucedida.</summary>
    public bool IsSuccess => _failure is null;

    /// <summary>
    /// Status HTTP: o da falha (o mesmo escrito na resposta) ou o de sucesso. É <c>null</c> só quando o status de sucesso
    /// depende do formato configurado (<see cref="CqrsEmptyHttpResult"/>: 204 ou 200).
    /// </summary>
    public int? StatusCode => _failure?.StatusCode ?? SuccessStatusCode;

    /// <summary>Status de sucesso fixo, ou <c>null</c> se depender do formato.</summary>
    internal abstract int? SuccessStatusCode { get; }

    internal abstract Task WriteSuccessAsync(HttpContext httpContext);

    /// <inheritdoc />
    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        return _failure is null ? WriteSuccessAsync(httpContext) : HttpResponseWriter.WriteFailureAsync(httpContext, _failure);
    }

    /// <inheritdoc />
    public Task ExecuteResultAsync(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ExecuteAsync(context.HttpContext);
    }
}

/// <summary>
/// Resposta de um <see cref="Result"/> sem valor. Em <see cref="HttpErrorFormat.ProblemDetails"/>, sucesso é HTTP 204 sem
/// corpo; em <see cref="HttpErrorFormat.ApiResponse"/>, HTTP 200 com o envelope <see cref="ApiResponse"/>.
/// Criada por <see cref="ResultHttpExtensions.ToHttpResult(Result, string?)"/>.
/// </summary>
public sealed class CqrsEmptyHttpResult : CqrsHttpResult, IEndpointMetadataProvider
{
    private readonly string? _successMessage;

    internal CqrsEmptyHttpResult(Result result, string? successMessage) : base(result) => _successMessage = successMessage;

    internal override int? SuccessStatusCode => null;

    internal override Task WriteSuccessAsync(HttpContext httpContext)
    {
        if (!HttpResponseWriter.IsApiResponse(httpContext))
        {
            httpContext.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        }

        return HttpResponseWriter.WriteEnvelopeAsync(httpContext,
            ApiResponse.Ok(_successMessage, HttpResponseWriter.Clock(httpContext)), location: null, locationRejected: false);
    }

    /// <inheritdoc />
    static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        HttpResultMetadata.Populate(builder,
            problemDetails: new(StatusCodes.Status204NoContent, null),
            apiResponse: new(StatusCodes.Status200OK, typeof(ApiResponse)));
}

/// <summary>
/// Resposta HTTP 204 (sem corpo) em sucesso, nos dois formatos. Em falha, o status e os erros conforme o tipo do erro, no
/// formato configurado. Criada por <see cref="ResultHttpExtensions.ToNoContentHttpResult(Result)"/>.
/// </summary>
public sealed class CqrsNoContentHttpResult : CqrsHttpResult, IEndpointMetadataProvider
{
    internal CqrsNoContentHttpResult(Result result) : base(result)
    {
    }

    internal override int? SuccessStatusCode => StatusCodes.Status204NoContent;

    internal override Task WriteSuccessAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        HttpResultMetadata.Populate(builder,
            problemDetails: new(StatusCodes.Status204NoContent, null),
            apiResponse: new(StatusCodes.Status204NoContent, null));
}

/// <summary>
/// Resposta de um <see cref="Result{T}"/>: HTTP 200 com o valor direto (<see cref="HttpErrorFormat.ProblemDetails"/>) ou
/// dentro do envelope <see cref="ApiResponse{T}"/> (<see cref="HttpErrorFormat.ApiResponse"/>). Criada por
/// <see cref="ResultHttpExtensions.ToHttpResult{T}(Result{T}, string?)"/>.
/// </summary>
/// <typeparam name="T">Tipo do valor retornado.</typeparam>
public sealed class CqrsHttpResult<T> : CqrsHttpResult, IEndpointMetadataProvider
{
    private readonly T? _value;
    private readonly string? _successMessage;

    internal CqrsHttpResult(Result<T> result, string? successMessage) : base(result)
    {
        if (result.IsSuccess)
            _value = result.Value;
        _successMessage = successMessage;
    }

    internal override int? SuccessStatusCode => StatusCodes.Status200OK;

    internal override Task WriteSuccessAsync(HttpContext httpContext) =>
        HttpResponseWriter.IsApiResponse(httpContext)
            ? HttpResponseWriter.WriteEnvelopeAsync(httpContext,
                ApiResponse<T>.Ok(_value!, _successMessage, HttpResponseWriter.Clock(httpContext)), location: null, locationRejected: false)
            : HttpResponseWriter.WriteValueAsync(httpContext, StatusCodes.Status200OK, _value, typeof(T), location: null,
                locationRejected: false);

    /// <inheritdoc />
    static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        HttpResultMetadata.Populate(builder,
            problemDetails: new(StatusCodes.Status200OK, typeof(T)),
            apiResponse: new(StatusCodes.Status200OK, typeof(ApiResponse<T>)));
}

/// <summary>
/// Resposta de uma consulta paginada: HTTP 200 com <see cref="PagedBody{T}"/> (itens e <c>pagination</c>) em
/// <see cref="HttpErrorFormat.ProblemDetails"/>, ou com o envelope <see cref="PagedResponse{T}"/> em
/// <see cref="HttpErrorFormat.ApiResponse"/>. Criada por
/// <see cref="ResultHttpExtensions.ToHttpResult{T}(Result{PagedResult{T}}, string?)"/>.
/// </summary>
/// <typeparam name="T">Tipo dos itens.</typeparam>
public sealed class CqrsPagedHttpResult<T> : CqrsHttpResult, IEndpointMetadataProvider
{
    private readonly PagedResult<T>? _page;
    private readonly string? _successMessage;

    internal CqrsPagedHttpResult(Result<PagedResult<T>> result, string? successMessage) : base(result)
    {
        if (result.IsSuccess)
        {
            _page = result.Value;
            // Valida (nulos, faixas e consistência dos totais) na criação, como o envelope, nos dois formatos
            _ = PagedResponse<T>.Create(_page);
        }

        _successMessage = successMessage;
    }

    internal override int? SuccessStatusCode => StatusCodes.Status200OK;

    internal override Task WriteSuccessAsync(HttpContext httpContext) =>
        HttpResponseWriter.IsApiResponse(httpContext)
            ? HttpResponseWriter.WriteEnvelopeAsync(httpContext, PagedResponse<T>.Create(_page!, _successMessage) with
            {
                Timestamp = HttpResponseWriter.Clock(httpContext).GetUtcNow()
            }, location: null, locationRejected: false)
            : HttpResponseWriter.WriteValueAsync(httpContext, StatusCodes.Status200OK, new PagedBody<T>(_page!.Items, _page.Pagination),
                typeof(PagedBody<T>), location: null, locationRejected: false);

    /// <inheritdoc />
    static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        HttpResultMetadata.Populate(builder,
            problemDetails: new(StatusCodes.Status200OK, typeof(PagedBody<T>)),
            apiResponse: new(StatusCodes.Status200OK, typeof(PagedResponse<T>)));
}

/// <summary>
/// Resposta HTTP 201 (recurso criado) com o cabeçalho <c>Location</c>: o valor direto (<see cref="HttpErrorFormat.ProblemDetails"/>)
/// ou o envelope <see cref="ApiResponse{T}"/> (<see cref="HttpErrorFormat.ApiResponse"/>). Em falha, o status e os erros
/// conforme o tipo do erro, sem <c>Location</c>. Criada por
/// <see cref="ResultHttpExtensions.ToCreatedHttpResult{T}(Result{T}, Func{T, string}, string?)"/>.
/// </summary>
/// <typeparam name="T">Tipo dos dados do recurso criado.</typeparam>
public sealed class CqrsCreatedHttpResult<T> : CqrsHttpResult, IEndpointMetadataProvider
{
    private readonly T? _value;
    private readonly string? _successMessage;

    internal CqrsCreatedHttpResult(Result<T> result, string? location, bool locationRejected, string? successMessage) : base(result)
    {
        if (result.IsSuccess)
        {
            _value = result.Value;
            Location = location;
            LocationRejected = locationRejected;
        }

        _successMessage = successMessage;
    }

    /// <summary>Cabeçalho <c>Location</c> (somente em sucesso e se a URL for um caminho relativo seguro).</summary>
    public string? Location { get; }

    /// <summary>A URL informada para o <c>Location</c> não era um caminho relativo seguro e foi descartada (registrado em log).</summary>
    internal bool LocationRejected { get; }

    internal override int? SuccessStatusCode => StatusCodes.Status201Created;

    internal override Task WriteSuccessAsync(HttpContext httpContext) =>
        HttpResponseWriter.IsApiResponse(httpContext)
            ? HttpResponseWriter.WriteEnvelopeAsync(httpContext,
                ApiResponse<T>.Created(_value!, _successMessage, HttpResponseWriter.Clock(httpContext)), Location, LocationRejected)
            : HttpResponseWriter.WriteValueAsync(httpContext, StatusCodes.Status201Created, _value, typeof(T), Location, LocationRejected);

    /// <inheritdoc />
    static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
        HttpResultMetadata.Populate(builder,
            problemDetails: new(StatusCodes.Status201Created, typeof(T)),
            apiResponse: new(StatusCodes.Status201Created, typeof(ApiResponse<T>)));
}

/// <summary>Resposta de falha com status e mensagem definidos pelo pacote (ex.: pré-condição de <c>If-Match</c>).</summary>
internal sealed class CqrsFailureHttpResult(ApiResponse failure) : CqrsHttpResult(failure)
{
    internal override int? SuccessStatusCode => null;

    internal override Task WriteSuccessAsync(HttpContext httpContext) => Task.CompletedTask;
}
