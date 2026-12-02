// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>Registers the middleware that translates application exceptions into consistent API errors.</summary>
    public static class ExceptionHandlingExtensions
    {
        /// <summary>Adds the shared exception handling middleware to the request pipeline.</summary>
        /// <param name="app">Application whose services or middleware pipeline receive the configuration.</param>
        /// <returns>The application pipeline with shared error handling registered.</returns>
        public static IApplicationBuilder UseApplicationExceptionHandling(this IApplicationBuilder app)
        {
            return app.UseMiddleware<ExceptionHandlingMiddleware>();
        }
    }
}
