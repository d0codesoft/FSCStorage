// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace fsc_adm_cli.Infrastructure
{
    /// <summary>Reports a bootstrap configuration failure before an administrative request is sent.</summary>
    public sealed class AdminConfException : Exception
    {
        /// <summary>Initializes a new instance of the AdminConfException class.</summary>
        /// <param name="message">Operation context included in an error message.</param>
        public AdminConfException(string message)
            : base(message)
        {
        }

        /// <summary>Initializes a new instance of the AdminConfException class.</summary>
        /// <param name="message">Operation context included in an error message.</param>
        /// <param name="innerException">Underlying input or configuration error.</param>
        public AdminConfException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
