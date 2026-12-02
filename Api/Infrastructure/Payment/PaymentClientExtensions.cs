using Api.Protos;
using Grpc.Core;
using Grpc.Net.Client.Configuration;

// "Payments", not "Payment": a namespace of that name would hide the generated Payment class.
namespace Api.Infrastructure.Payments;

public static class PaymentClientExtensions
{
    /// <summary>
    /// The gRPC client for PaymentService. TryMakeSubscription is retried while PaymentService is unavailable: its
    /// request_id makes asking again safe. The call's deadline covers all attempts together.
    /// </summary>
    public static IHttpClientBuilder AddPaymentClient(this IServiceCollection services, IConfiguration configuration) =>
        services.AddGrpcClient<Payment.PaymentClient>(o =>
                o.Address = new Uri(configuration["PaymentService:GrpcUrl"]
                    ?? throw new InvalidOperationException("'PaymentService:GrpcUrl' is not configured.")))
            .ConfigureChannel(o => o.ServiceConfig = new ServiceConfig
            {
                MethodConfigs =
                {
                    new MethodConfig
                    {
                        Names = { new MethodName { Service = Payment.Descriptor.FullName, Method = "TryMakeSubscription" } },
                        RetryPolicy = new RetryPolicy
                        {
                            MaxAttempts = 4,
                            InitialBackoff = TimeSpan.FromMilliseconds(500),
                            MaxBackoff = TimeSpan.FromSeconds(4),
                            BackoffMultiplier = 2,
                            RetryableStatusCodes = { StatusCode.Unavailable }
                        }
                    }
                }
            });
}
