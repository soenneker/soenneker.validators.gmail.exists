using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Soenneker.Extensions.String;
using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.HttpClientCache.Abstract;
using Soenneker.Utils.RateLimiting.Executor;
using Soenneker.Utils.RateLimiting.Factory.Abstract;
using Soenneker.Validators.Gmail.Exists.Abstract;

namespace Soenneker.Validators.Gmail.Exists;

/// <inheritdoc cref="IGmailExistsValidator" />
public sealed class GmailExistsValidator : Validator.Validator, IGmailExistsValidator
{
    private readonly IHttpClientCache _httpClientCache;
    private readonly IRateLimitingFactory _rateLimitingFactory;

    private readonly TimeSpan _interval;

    public GmailExistsValidator(IHttpClientCache httpClientCache, ILogger<GmailExistsValidator> logger, IRateLimitingFactory rateLimitingFactory, IConfiguration configuration) : base(logger)
    {
        _httpClientCache = httpClientCache;
        _rateLimitingFactory = rateLimitingFactory;

        const string key = $"{nameof(GmailExistsValidator)}:IntervalMs";

        var intervalMs = configuration.GetValue<int?>(key);

        if (intervalMs != null)
            _interval = TimeSpan.FromMilliseconds(intervalMs.Value);
        else
        {
            if (Logger.IsEnabled(LogLevel.Debug))
                Logger.LogDebug("{key} config was not set, defaulting to 3000ms rate limiting interval", key);
            _interval = TimeSpan.FromMilliseconds(3000);
        }
    }

    public async ValueTask<bool?> EmailExists(string email, CancellationToken cancellationToken = default)
    {
        RateLimitingExecutor rateLimiter = await _rateLimitingFactory.Get(nameof(GmailExistsValidator), _interval, cancellationToken).NoSync();

        return await rateLimiter.Execute(ct => EmailExistsWithoutLimit(email, ct), cancellationToken).NoSync();
    }

    public async ValueTask<bool?> EmailExistsWithoutLimit(string email, CancellationToken cancellationToken = default)
    {
        Logger.LogDebug("Checking Gmail account existence using the public-calendar response heuristic");

        string escapedEmail = Uri.EscapeDataString(email);
        var url = $"https://calendar.google.com/calendar/ical/{escapedEmail}/public/basic.ics";

        HttpClient client = await _httpClientCache.Get(nameof(GmailExistsValidator), cancellationToken: cancellationToken).NoSync();

        try
        {
            using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).NoSync();

            if (response.Headers.TryGetValues("x-frame-options", out IEnumerable<string>? frameOptions))
            {

                foreach (string option in frameOptions)
                {
                    if (option.EqualsIgnoreCase("SAMEORIGIN"))
                    {
                        Logger.LogDebug("The Gmail public-calendar response matched the existence heuristic");
                        return true;
                    }
                }
            }
        }
        catch (HttpRequestException e)
        {
            Logger.LogWarning(e, "The Gmail public-calendar request failed: {message}", e.Message);
            return null;
        }

        Logger.LogDebug("The Gmail public-calendar response did not match the existence heuristic");
        return false;
    }

    /// <summary>
    /// Releases resources used by the current instance.
    /// </summary>
    public void Dispose()
    {
        // The cache is a shared singleton and owns the named client.
    }

    /// <summary>
    /// Asynchronously releases resources used by the current instance.
    /// </summary>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public ValueTask DisposeAsync()
    {
        // The cache is a shared singleton and owns the named client.
        return ValueTask.CompletedTask;
    }
}
