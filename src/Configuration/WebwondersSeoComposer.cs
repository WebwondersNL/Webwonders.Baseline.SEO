using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Web.Common.ApplicationBuilder;
using Webwonders.Baseline.SEO.NotificationHandlers;
using Webwonders.Baseline.SEO.Services;

namespace Webwonders.Baseline.SEO.Configuration;

public class WebwondersSeoComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.AddOptions<IndexNowSettings>().Bind(builder.Config.GetSection(IndexNowSettings.ConfigurationName));

        builder.Services.AddHttpClient(IndexNowBackgroundSender.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        builder.Services.AddTransient<IndexNowUrlCollector>();
        builder.Services.AddTransient<IndexNowSubmitter>();
        builder.Services.AddSingleton<IndexNowSendQueue>();
        builder.Services.AddHostedService<IndexNowBackgroundSender>();

        builder
            .AddNotificationHandler<ContentPublishingNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentPublishedNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentUnpublishingNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentUnpublishedNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentMovingNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentMovedNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentMovingToRecycleBinNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentMovedToRecycleBinNotification, IndexNowContentHandler>()
            .AddNotificationHandler<ContentDeletingNotification, IndexNowContentHandler>();

        // Serves /{key}.txt on every host. Runs before Umbraco routing, so a site's own request options don't matter.
        builder.Services.Configure<UmbracoPipelineOptions>(options =>
        {
            options.AddFilter(new UmbracoPipelineFilter("WebwondersIndexNowKeyFile")
            {
                PrePipeline = app => app.Use(async (context, next) =>
                {
                    var settings = context.RequestServices.GetRequiredService<IOptionsMonitor<IndexNowSettings>>().CurrentValue;
                    var request = context.Request;

                    if (settings.IsActive()
                        && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
                        && string.Equals(request.Path.Value, $"/{settings.Key}.txt", StringComparison.Ordinal))
                    {
                        context.Response.ContentType = "text/plain; charset=utf-8";
                        if (HttpMethods.IsGet(request.Method))
                        {
                            await context.Response.WriteAsync(settings.Key!);
                        }

                        return;
                    }

                    await next();
                })
            });
        });
    }
}
