namespace OpenRevenue.Application.Common.Messaging;

/// <summary>A command or query that produces <typeparamref name="TResponse"/>.</summary>
public interface IRequest<out TResponse>;

public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken);
}

/// <summary>Dispatches a request to its single handler after running all FluentValidation validators for it.</summary>
public interface ISender
{
    Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);
}
