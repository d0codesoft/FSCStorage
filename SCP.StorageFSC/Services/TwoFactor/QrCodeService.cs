// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using QRCoder;
using scp.filestorage.Services.Auth;

namespace scp.filestorage.Services.TwoFactor
{
    /// <summary>
    /// Generates QR codes for authenticator application setup.
    /// </summary>
    public sealed class QrCodeService : IQrCodeService
    {
        /// <summary>Renders enrollment content as a QR code image.</summary>
        /// <param name="text">Text encoded in the QR symbol.</param>
        /// <returns>The PNG image encoded as Base64 text.</returns>
        public string GeneratePngBase64(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("QR code text cannot be empty.", nameof(text));

            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);

            var qrCode = new PngByteQRCode(data);
            var bytes = qrCode.GetGraphic(20);

            return Convert.ToBase64String(bytes);
        }
    }
}
