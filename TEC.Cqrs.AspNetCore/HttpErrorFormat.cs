namespace TEC.Cqrs.AspNetCore;

/// <summary>Formato do corpo das respostas HTTP do TEC.Cqrs.AspNetCore (<see cref="CqrsAspNetCoreOptions.ErrorFormat"/>).</summary>
public enum HttpErrorFormat
{
    /// <summary>
    /// Padrão. Sucesso devolve o valor direto (sem envelope) e falha devolve <c>application/problem+json</c>
    /// (RFC 9457, <see cref="ProblemResponse"/>).
    /// </summary>
    ProblemDetails = 0,

    /// <summary>
    /// Envelope <c>ApiResponse</c> do TEC.Cqrs 0.0.x, em sucesso e em falha (<c>application/json</c>), para consumidores
    /// que ainda esperam esse formato.
    /// </summary>
    ApiResponse = 1
}
