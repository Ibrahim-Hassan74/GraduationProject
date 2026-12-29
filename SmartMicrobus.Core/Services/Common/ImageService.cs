using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.ServiceContracts.Common;
using SkiaSharp;
using Microsoft.Extensions.Localization;

namespace SmartMicrobus.Core.Services.Common
{
    public class ImageService : IImageService
    {
        private const int AvatarSize = 512;
        private const long MaxAvatarPixels = 40_000_000;
        private const int JpegQuality = 85;

        private readonly IFileProvider _fileProvider;
        private readonly IWebHostEnvironment _webHostEnvironment;
        private readonly IStringLocalizer<ImageService> _localizer;

        public ImageService(IFileProvider fileProvider, IWebHostEnvironment webHostEnvironment, IStringLocalizer<ImageService> localizer)
        {
            _fileProvider = fileProvider;
            _webHostEnvironment = webHostEnvironment;
            _localizer = localizer;
        }

        public async Task<List<string>> AddImageAsync(IFormFileCollection files, string src)
        {
            var saveImageSrc = new List<string>();
            if (files == null || files.Count == 0)
            {
                throw new ArgumentException(
                    _localizer["File_No_Files_Provided"],
                    nameof(files)
                );
            }

            if (string.IsNullOrWhiteSpace(src))
            {
                throw new ArgumentException(
                    _localizer["File_Source_Folder_Required"],
                    nameof(src)
                );
            }
            src = src.Replace(" ", "");
            var path = Path.Combine(_webHostEnvironment.WebRootPath, "Images", src);
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);
            foreach (var file in files)
            {
                if (file.Length > 0)
                {
                    var fileName = $"{Guid.NewGuid()}_{file.FileName}";
                    var imagePath = Path.Combine(path, fileName);
                    using (var stream = new FileStream(imagePath, FileMode.Create))
                    {
                        await file.CopyToAsync(stream);
                    }
                    saveImageSrc.Add(Path.Combine("Images", src, fileName));
                }
            }
            return saveImageSrc;
        }

        public async Task<string> SaveUserAvatarAsync(IFormFile file, string folder, ImageCropDTO? crop)
        {
            ArgumentNullException.ThrowIfNull(file);

            var rootPath = Path.Combine(_webHostEnvironment.WebRootPath, "Images", folder);
            var fileName = $"{Guid.NewGuid()}.jpg";
            var fullPath = Path.Combine(rootPath, fileName);

            using var encoded = await RenderAvatarJpegAsync(file, crop);

            if (!Directory.Exists(rootPath))
                Directory.CreateDirectory(rootPath);

            await using var encodedStream = encoded.AsStream();
            await using var outputStream = new FileStream(
                fullPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);
            await encodedStream.CopyToAsync(outputStream);

            return Path.Combine("Images", folder, fileName)
                .Replace("\\", "/");
        }

        private static async Task<SKData> RenderAvatarJpegAsync(IFormFile file, ImageCropDTO? crop)
        {
            await using var inputStream = file.OpenReadStream();
            MemoryStream? bufferedStream = null;
            try
            {
                Stream codecStream = inputStream;
                if (!inputStream.CanSeek)
                {
                    bufferedStream = new MemoryStream();
                    await inputStream.CopyToAsync(bufferedStream);
                    bufferedStream.Position = 0;
                    codecStream = bufferedStream;
                }

                using var codec = SKCodec.Create(codecStream);
                if (codec is null)
                {
                    throw new InvalidDataException("Invalid or unsupported image file.");
                }

                var info = codec.Info;
                if (info.Width <= 0 || info.Height <= 0)
                {
                    throw new InvalidDataException("Image has invalid dimensions.");
                }

                if ((long)info.Width * info.Height > MaxAvatarPixels)
                {
                    throw new InvalidDataException(
                        $"Image pixel count exceeds the maximum allowed limit of {MaxAvatarPixels}.");
                }

                SKRect sourceRect;
                if (crop is not null)
                {
                    if (crop.X < 0 ||
                        crop.Y < 0 ||
                        crop.Width <= 0 ||
                        crop.Height <= 0 ||
                        (long)crop.X + crop.Width > info.Width ||
                        (long)crop.Y + crop.Height > info.Height)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(crop),
                            "Crop rectangle must have positive dimensions within the source image bounds.");
                    }

                    sourceRect = SKRect.Create(crop.X, crop.Y, crop.Width, crop.Height);
                }
                else
                {
                    sourceRect = SKRect.Create(0, 0, info.Width, info.Height);
                }

                var alphaType = info.AlphaType == SKAlphaType.Opaque
                    ? SKAlphaType.Opaque
                    : SKAlphaType.Premul;
                var decodeInfo = new SKImageInfo(info.Width, info.Height, SKImageInfo.PlatformColorType, alphaType);

                using var sourceBitmap = new SKBitmap(decodeInfo);
                var pixelsPtr = sourceBitmap.GetPixels();
                if (pixelsPtr == IntPtr.Zero)
                {
                    throw new InvalidDataException("Failed to allocate pixel buffer for image.");
                }

                var decodeResult = codec.GetPixels(decodeInfo, pixelsPtr);
                if (decodeResult != SKCodecResult.Success)
                {
                    throw new InvalidDataException($"Failed to decode image ({decodeResult}).");
                }

                using var sourceImage = SKImage.FromBitmap(sourceBitmap);
                if (sourceImage is null)
                {
                    throw new InvalidDataException("Failed to create image from decoded bitmap.");
                }

                var targetInfo = new SKImageInfo(AvatarSize, AvatarSize, SKImageInfo.PlatformColorType, SKAlphaType.Opaque);
                using var targetBitmap = new SKBitmap(targetInfo);
                using var canvas = new SKCanvas(targetBitmap);
                canvas.Clear(SKColors.White);

                var destRect = SKRect.Create(0, 0, AvatarSize, AvatarSize);
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
                canvas.DrawImage(sourceImage, sourceRect, destRect, sampling);
                canvas.Flush();

                return targetBitmap.Encode(SKEncodedImageFormat.Jpeg, JpegQuality)
                    ?? throw new InvalidOperationException("Failed to encode avatar image as JPEG.");
            }
            finally
            {
                if (bufferedStream is not null)
                {
                    await bufferedStream.DisposeAsync();
                }
            }
        }

        public bool DeleteImageAsync(string src)
        {
            if (string.IsNullOrWhiteSpace(src))
            {
                throw new ArgumentException(
                    _localizer["File_Source_Path_Required"],
                    nameof(src)
                );
            }

            var info = _fileProvider.GetFileInfo(src);
            if (!info.Exists) info = _fileProvider.GetFileInfo(src.Replace(" ", ""));

            if (!info.Exists)
            {
                //throw new FileNotFoundException(
                //_localizer["File_Not_Found"],
                //    src
                //);
                return false;
            }

            var root = info.PhysicalPath;
            if (!File.Exists(root))
            {
                return false;
            }
            File.Delete(root);

            return true;
        }

    }
}
