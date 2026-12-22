using System;
using Microsoft.Extensions.Logging;

namespace Soenneker.Cosmos.Repository
{
    internal static class CosmosRepositoryStatics
    {
        public static readonly Action<ILogger, string?, string, double, Exception?> LogDelay =
            LoggerMessage.Define<string?, string, double>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type}) w/ {delayMs}ms delay between docs");

        public static readonly Action<ILogger, string?, string, Exception?> LogOperation =
            LoggerMessage.Define<string?, string>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type})");

        public static readonly Action<ILogger, string?, string, Soenneker.Enums.CrudEventTypes.CrudEventType, string, Exception?> LogAudit =
            LoggerMessage.Define<string?, string, Soenneker.Enums.CrudEventTypes.CrudEventType, string>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type}): event {eventType}, entity {entityId}");

        public static readonly Action<ILogger, string?, string, double, Exception?> LogDelayWarning =
            LoggerMessage.Define<string?, string, double>(LogLevel.Warning, default,
                "-- COSMOS: {method} ({type}) w/ {delayMs}ms delay between docs");

        public static readonly Action<ILogger, string?, string, Exception?> LogFinished =
            LoggerMessage.Define<string?, string>(LogLevel.Debug, default,
                "-- COSMOS: Finished {method} ({type})");

        public static readonly Action<ILogger, string?, string, Exception?> LogWarning =
            LoggerMessage.Define<string?, string>(LogLevel.Warning, default,
                "-- COSMOS: {method} ({type})");

        public static readonly Action<ILogger, string?, string, string, string, Exception?> LogDeleteItem =
            LoggerMessage.Define<string?, string, string, string>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type}): DocID: {documentId}, PartitionKey: {partitionKey}");

        public static readonly Action<ILogger, int, Exception?> LogRows =
            LoggerMessage.Define<int>(LogLevel.Debug, default,
                "Number of rows to be deleted in page: {rows}");

        public static readonly Action<ILogger, string?, string, int, bool, string, Exception?> LogPagedQuery =
            LoggerMessage.Define<string?, string, int, bool, string>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type}): pageSize: {pageSize}, hasContinuationToken: {hasToken}, Query: {query}");

        public static readonly Action<ILogger, string?, string, string, Exception?> LogQuery =
            LoggerMessage.Define<string?, string, string>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type}): {query}");

        public static readonly Action<ILogger, string?, string, Exception?> LogLinqQuery =
            LoggerMessage.Define<string?, string>(LogLevel.Debug, default,
                "-- COSMOS: {method} ({type}): LINQ query");

        public static readonly Action<ILogger, string?, string, string?, Exception?> LogItem =
            LoggerMessage.Define<string?, string, string?>(LogLevel.Debug, default, "-- COSMOS: {method} ({type}): {id}",
                new LogDefineOptions { SkipEnabledCheck = true });

        public static readonly string[] IdParameterNames =
        [
            "@i0","@i1","@i2","@i3","@i4","@i5","@i6","@i7","@i8","@i9",
            "@i10","@i11","@i12","@i13","@i14","@i15","@i16","@i17","@i18","@i19",
            "@i20","@i21","@i22","@i23","@i24","@i25","@i26","@i27","@i28","@i29",
            "@i30","@i31","@i32","@i33","@i34","@i35","@i36","@i37","@i38","@i39",
            "@i40","@i41","@i42","@i43","@i44","@i45","@i46","@i47","@i48","@i49"
        ];

        public static readonly string[] IdInQueryTexts = BuildIdInQueryTexts();

        private static string[] BuildIdInQueryTexts()
        {
            var results = new string[IdParameterNames.Length];
            var query = new System.Text.StringBuilder(32 + IdParameterNames.Length * 6);
            query.Append("SELECT * FROM c WHERE c.id IN (");

            for (var i = 0; i < IdParameterNames.Length; i++)
            {
                if (i != 0)
                    query.Append(',');

                query.Append(IdParameterNames[i]);
                query.Append(')');
                results[i] = query.ToString();
                query.Length--;
            }

            return results;
        }
    }
}
