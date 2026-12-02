using System.Net;
using System.Net.Http.Headers;
using Api.Infrastructure.Payments;
using Api.Protos;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Tests;

/// <summary>The registered PaymentService client, with the network replaced by <see cref="FakePaymentServer"/>.</summary>
public class PaymentClientRetryTests
{
    [Fact]
    public async Task TryMakeSubscription_is_asked_again_with_the_same_request_while_PaymentService_is_unavailable()
    {
        var server = new FakePaymentServer(StatusCode.Unavailable, StatusCode.Unavailable, StatusCode.OK);
        await using var services = Services(server);

        var answer = await services.GetRequiredService<Payment.PaymentClient>().TryMakeSubscriptionAsync(
            new TryMakeSubscriptionRequest { RequestId = "request-1" }, deadline: DateTime.UtcNow.AddSeconds(30));

        Assert.Equal("SUCCESSFUL", answer.Status);
        Assert.Equal(3, server.Requests.Count);
        Assert.All(server.Requests, body => Assert.Equal(server.Requests[0], body));
    }

    [Fact]
    public async Task TryMakeSubscription_gives_up_after_four_attempts()
    {
        var server = new FakePaymentServer(StatusCode.Unavailable);
        await using var services = Services(server);
        var client = services.GetRequiredService<Payment.PaymentClient>();

        var error = await Assert.ThrowsAsync<RpcException>(async () => await client.TryMakeSubscriptionAsync(
            new TryMakeSubscriptionRequest(), deadline: DateTime.UtcNow.AddSeconds(30)));

        Assert.Equal(StatusCode.Unavailable, error.StatusCode);
        Assert.Equal(4, server.Requests.Count);
    }

    [Fact]
    public async Task TryMakeSubscription_is_not_retried_on_other_errors()
    {
        var server = new FakePaymentServer(StatusCode.InvalidArgument);
        await using var services = Services(server);
        var client = services.GetRequiredService<Payment.PaymentClient>();

        await Assert.ThrowsAsync<RpcException>(async () => await client.TryMakeSubscriptionAsync(
            new TryMakeSubscriptionRequest(), deadline: DateTime.UtcNow.AddSeconds(30)));

        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Other_calls_are_not_retried()
    {
        var server = new FakePaymentServer(StatusCode.Unavailable);
        await using var services = Services(server);
        var client = services.GetRequiredService<Payment.PaymentClient>();

        await Assert.ThrowsAsync<RpcException>(async () => await client.StopSubscriptionAsync(
            new StopSubscriptionRequest(), deadline: DateTime.UtcNow.AddSeconds(30)));

        Assert.Single(server.Requests);
    }

    private static ServiceProvider Services(FakePaymentServer server)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PaymentService:GrpcUrl"] = "http://payments.test" })
            .Build();
        var services = new ServiceCollection();
        services.AddPaymentClient(configuration).ConfigurePrimaryHttpMessageHandler(() => server);
        return services.BuildServiceProvider();
    }

    /// <summary>Answers the n-th call with the n-th status (the last one repeats); OK carries a successful subscription.</summary>
    private sealed class FakePaymentServer(params StatusCode[] statuses) : HttpMessageHandler
    {
        public List<byte[]> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = new MemoryStream();
            await request.Content!.CopyToAsync(body, ct);
            Requests.Add(body.ToArray());
            var status = statuses[Math.Min(Requests.Count, statuses.Length) - 1];

            var ok = status == StatusCode.OK;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Version = HttpVersion.Version20,
                Content = new ByteArrayContent(ok ? Frame(new TryMakeSubscriptionResponse { Status = "SUCCESSFUL" }) : [])
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            // An error is a "trailers-only" answer: the status comes with the headers.
            (ok ? response.TrailingHeaders : response.Headers).Add("grpc-status", ((int)status).ToString());
            return response;
        }

        // A gRPC message: one "not compressed" byte, the length (big endian), the protobuf.
        private static byte[] Frame(IMessage message)
        {
            var payload = message.ToByteArray();
            return [0, 0, 0, 0, (byte)payload.Length, .. payload];
        }
    }
}
