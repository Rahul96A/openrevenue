using System.Collections.Concurrent;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace OpenRevenue.Application.Common.Messaging;

internal sealed class Sender(IServiceProvider services) : ISender
{
    private static readonly ConcurrentDictionary<(Type Request, Type Response), object> Invokers = new();

    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var invoker = (HandlerInvoker<TResponse>)Invokers.GetOrAdd((request.GetType(), typeof(TResponse)), static key =>
            Activator.CreateInstance(typeof(HandlerInvoker<,>).MakeGenericType(key.Request, key.Response))!);
        return invoker.InvokeAsync(request, services, cancellationToken);
    }

    private abstract class HandlerInvoker<TResponse>
    {
        public abstract Task<TResponse> InvokeAsync(IRequest<TResponse> request, IServiceProvider services, CancellationToken ct);
    }

    private sealed class HandlerInvoker<TRequest, TResponse> : HandlerInvoker<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public override async Task<TResponse> InvokeAsync(IRequest<TResponse> request, IServiceProvider services, CancellationToken ct)
        {
            var typed = (TRequest)request;
            var validators = services.GetServices<IValidator<TRequest>>().ToArray();
            if (validators.Length > 0)
            {
                var context = new ValidationContext<TRequest>(typed);
                var failures = new List<FluentValidation.Results.ValidationFailure>();
                foreach (var validator in validators)
                {
                    var result = await validator.ValidateAsync(context, ct);
                    failures.AddRange(result.Errors);
                }

                if (failures.Count > 0)
                {
                    throw new ValidationException(failures);
                }
            }

            var handler = services.GetRequiredService<IRequestHandler<TRequest, TResponse>>();
            return await handler.HandleAsync(typed, ct);
        }
    }
}
