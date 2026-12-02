// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Text.Json;
using System.Text.Json.Serialization;

namespace fsc_adm_cli.Infrastructure
{
    /// <summary>Defines the JSON settings used for API payloads and console representations.</summary>
    public static class JsonOptions
    {
        /// <summary>JSON options for case-insensitive wire-name matching and null omission.</summary>
        public static readonly JsonSerializerOptions Default = new()
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>Indented JSON options for human-readable console output.</summary>
        public static readonly JsonSerializerOptions Pretty = new(Default)
        {
            WriteIndented = true
        };
    }
}
