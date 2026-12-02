// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Generates QR codes.
    /// </summary>
    public interface IQrCodeService
    {
        /// <summary>
        /// Generates a PNG QR code encoded as Base64 string.
        /// </summary>
        /// <param name="text">Text to encode in the QR symbol.</param>
        /// <returns>The rendered PNG encoded as Base64 text.</returns>
        string GeneratePngBase64(string text);
    }
}
