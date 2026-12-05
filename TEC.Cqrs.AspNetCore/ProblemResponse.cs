using TEC.Core.Responses.Pagination;

namespace TEC.Cqrs.AspNetCore;

/// <summary>
/// Corpo <c>application/problem+json</c> (RFC 9457) das falhas no formato <see cref="HttpErrorFormat.ProblemDetails"/>.
/// Em JSON: camelCase, na ordem das propriedades abaixo e sem as propriedades nulas.
/// </summary>
/// <remarks>
/// <para>Falhas internas (HTTP 500 e 502) nunca expõem mensagem, código nem detalhes: só <see cref="Type"/>
/// (<c>about:blank</c>), <see cref="Title"/> genérico, <see cref="Status"/>, <see cref="Instance"/> e <see cref="TraceId"/>.</para>
/// </remarks>
/// <example>
/// <code>
/// {"type":"urn:tec:problema:cliente-nao-encontrado","title":"Recurso não encontrado","status":404,
///  "detail":"Cliente não encontrado.","instance":"/clientes/42","codigo":"CLIENTE_NAO_ENCONTRADO",
///  "erros":[{"codigo":"CLIENTE_NAO_ENCONTRADO","mensagem":"Cliente não encontrado."}],"traceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
/// </code>
/// </example>
public sealed record ProblemResponse
{
    /// <summary><c>urn:tec:problema:&lt;código em minúsculas, com hífens&gt;</c>, ou <c>about:blank</c> sem código.</summary>
    public string Type { get; init; } = "about:blank";

    /// <summary>Título curto e fixo por tipo de erro (não varia com a requisição).</summary>
    public string Title { get; init; } = "";

    /// <summary>Status HTTP.</summary>
    public int Status { get; init; }

    /// <summary>Mensagem do primeiro erro. Omitida nas falhas internas (500 e 502).</summary>
    public string? Detail { get; init; }

    /// <summary>Caminho da requisição, sem a query string.</summary>
    public string? Instance { get; init; }

    /// <summary>Código do primeiro erro (ex.: <c>CLIENTE_NAO_ENCONTRADO</c>). Omitido nas falhas internas.</summary>
    public string? Codigo { get; init; }

    /// <summary>Todos os erros (um por campo, na validação). Omitido nas falhas internas e quando não há erros.</summary>
    public IReadOnlyList<ProblemError>? Erros { get; init; }

    /// <summary>Identificador de rastreamento (<c>Activity</c> atual ou <c>HttpContext.TraceIdentifier</c>), para correlação com os logs.</summary>
    public string? TraceId { get; init; }
}

/// <summary>Erro individual de um <see cref="ProblemResponse"/>.</summary>
/// <param name="Codigo">Código do erro (ex.: <c>CPF_INVALIDO</c>).</param>
/// <param name="Mensagem">Mensagem descritiva.</param>
/// <param name="Campo">Campo relacionado (omitido quando nulo).</param>
public sealed record ProblemError(string Codigo, string Mensagem, string? Campo = null);

/// <summary>
/// Corpo de sucesso de uma consulta paginada no formato <see cref="HttpErrorFormat.ProblemDetails"/>: os itens e o bloco
/// <c>pagination</c>, sem os campos do envelope.
/// </summary>
/// <typeparam name="T">Tipo dos itens.</typeparam>
/// <param name="Items">Itens da página.</param>
/// <param name="Pagination">Metadados de paginação.</param>
public sealed record PagedBody<T>(IReadOnlyList<T> Items, PaginationInfo Pagination);
