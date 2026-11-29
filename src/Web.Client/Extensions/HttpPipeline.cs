using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace Web.Client.Extensions;

public static class HttpPipeline
{
    extension(IHttpClientBuilder builder)
    {
        public IHttpClientBuilder AddCustomResilienceHandler()
        {
            // .NET registers a five-strategy resilience pipeline out of the box (Total Timeout, Retry, Circuit Breaker, Attempt Timeout, and Rate Limiter).
            builder.AddStandardResilienceHandler(options =>
            {
                options.Retry.MaxRetryAttempts = 3;
                options.Retry.BackoffType = DelayBackoffType.Exponential;
                options.Retry.UseJitter = true;

                options.Retry.ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .HandleResult(response =>
                        (int)response.StatusCode >= 500
                        || response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                        || response.StatusCode == System.Net.HttpStatusCode.RequestTimeout)
                    .Handle<HttpRequestException>();

                // Default is 2s
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);

                // Must be >= double the AttemptTimeout (30s * 2 = 60s)
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(60);

                // Default is 10s
                options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(2);
            });

            return builder;
        }
    }
}
