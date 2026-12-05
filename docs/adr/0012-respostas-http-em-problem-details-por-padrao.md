[🏠 TEC.Cqrs](../../README.md) › [📚 Documentação](../README.md) › [🏛️ ADRs](README.md) › ADR-0012

# ADR-0012: Respostas HTTP em `application/problem+json` (RFC 9457) por Padrão, com o Envelope `ApiResponse` como Opção

## Status
`Aceito` (0.1.0, **incompatível** com o 0.0.x)

## Contexto e Problema
O `TEC.Cqrs.AspNetCore` respondia sucesso e falha com o envelope `ApiResponse` do TEC.Core (`success`, `statusCode`,
`message`, `errors`, `timestamp`). Isso funciona, mas:

1. Clientes, gateways, ferramentas de observabilidade e geradores de cliente OpenAPI já entendem `application/problem+json`
   (RFC 9457) e o status HTTP como indicador de sucesso. O envelope duplica o status (`statusCode`) e o `success`.
2. O corpo de sucesso paga um envelope que o consumidor precisa desembrulhar.
3. Um erro de pré-condição (`If-Match`) e os erros de idempotência não tinham um formato comum com o das demais falhas.

## Decisão
1. **`CqrsAspNetCoreOptions.ErrorFormat`** (`HttpErrorFormat`): `ProblemDetails` (padrão) ou `ApiResponse` (o comportamento
   do 0.0.x, intacto). Vale para resultados, `UseTecExceptionHandler` e idempotência.
2. **Sucesso em `ProblemDetails`:** o valor direto (200), 201 + `Location` na criação, 204 para `Result` sem valor e, para
   paginados, `{ "items": [...], "pagination": {...} }` (`PagedBody<T>`).
3. **Falha em `ProblemDetails`:** `application/problem+json` com `type` (`urn:tec:problema:<código>`), `title` fixo por
   status, `status`, `detail`, `instance` (caminho sem query), `codigo`, `erros` e `traceId`. O status é o mesmo mapeamento
   `ErrorType` → HTTP. Falhas internas (500/502) saem só com `type` `about:blank`, `title` genérico, `status`, `instance` e
   `traceId`: nada de mensagem, código ou lista de erros.
4. **Escrita pelo próprio pacote:** o `ProblemResponse` é serializado por metadados gerados em compilação
   (`JsonSerializerContext`), sem `IProblemDetailsService`, para o formato ser o mesmo em qualquer host e seguro para
   trimming/Native AOT.
5. **OpenAPI acompanha o formato:** o metadado do endpoint lê o `ErrorFormat` do container (`EndpointBuilder.ApplicationServices`)
   quando o endpoint é construído; `ProblemDetails` descreve o valor e `ProblemResponse` (`application/problem+json`),
   `ApiResponse` descreve os envelopes.
6. **Concorrência:** `request.RequireIfMatch(currentRowVersion)` devolve 428 (`PRECONDICAO_OBRIGATORIA`) para `If-Match`
   ausente ou `*`, 412 Precondition Failed (`PRECONDICAO_FALHOU`) para versão divergente, inválida ou recurso sem versão e `null` se confere.

## Consequências

### Positivas
- Formato padrão da indústria, com o status HTTP como fonte única do resultado.
- O mascaramento de erros internos (ADR-0009) continua e ficou mais estrito: nem o código do erro interno sai.
- Migração de um passo para quem depende do envelope: `ErrorFormat = HttpErrorFormat.ApiResponse`.

### Negativas / Limitações
- **Incompatível:** consumidores do 0.0.x que leem `success`/`data` precisam adotar a opção `ApiResponse` ou o novo formato.
  Os tipos `ApiResponseHttpResult<T>`, `ApiResponseCreatedHttpResult<T>` e `ApiResponseNoContentHttpResult` foram
  substituídos por `CqrsHttpResult<T>` e derivados, e não implementam mais `IValueHttpResult`/`IContentTypeHttpResult`.
- O `JsonTypeInfoResolver` de apps AOT passa a registrar os valores (`T`, `PagedBody<T>`) em vez dos envelopes (que só são
  necessários no formato `ApiResponse`).
- O formato é global à aplicação (não por endpoint).
- O pacote passa a usar as sobrecargas com `TimeProvider` do `ApiResponse` (TEC.Core 0.1.0): a versão do TEC.Core publicada
  precisa ser a nova.

## Referências
- RFC 9457 (Problem Details for HTTP APIs) e RFC 9110 (seção 13.1.1, `If-Match`).
- ADR-0009 (mascaramento de erros e `Location`) e ADR-0008 (idempotência).
- Código: `TEC.Cqrs.AspNetCore.ResultHttpExtensions`, `CqrsHttpResult`, `ProblemResponse`, `HttpConcurrencyExtensions`.
