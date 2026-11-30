using System.Linq.Expressions;
using FluentValidation;

namespace StudentFleaMarket.Application.Media;

internal static class ImageFileRules
{
    internal static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/webp"
    };

    internal static readonly IReadOnlyDictionary<string, string[]> AllowedExtensions =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["image/jpeg"] = [".jpg", ".jpeg"],
            ["image/png"] = [".png"],
            ["image/webp"] = [".webp"]
        };

    internal static bool IsSafeFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name == Path.GetFileName(name) &&
        !name.Contains('/') &&
        !name.Contains('\\');

    internal static bool ExtensionMatchesContentType(string? fileName, string? contentType)
    {
        if (fileName is null || contentType is null || !AllowedExtensions.TryGetValue(contentType, out var extensions))
            return false;
        var extension = Path.GetExtension(fileName);
        return extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    internal static void ApplySingleImageRules<T>(
        AbstractValidator<T> validator,
        Expression<Func<T, string>> fileNameSelector,
        Expression<Func<T, string>> contentTypeSelector,
        Expression<Func<T, long>> sizeBytesSelector,
        long maxSizeBytes,
        string sizeErrorMessage)
    {
        var getFileName = fileNameSelector.Compile();
        var getContentType = contentTypeSelector.Compile();

        validator.RuleFor(fileNameSelector)
            .NotEmpty()
            .MaximumLength(255)
            .Must(IsSafeFileName)
            .WithMessage("File name must not contain a path.");
        validator.RuleFor(contentTypeSelector)
            .NotEmpty()
            .Must(AllowedContentTypes.Contains)
            .WithMessage("Only image/jpeg, image/png, and image/webp are allowed.");
        validator.RuleFor(sizeBytesSelector)
            .GreaterThan(0)
            .LessThanOrEqualTo(maxSizeBytes)
            .WithMessage(sizeErrorMessage);
        validator.RuleFor(x => x)
            .Must(x => ExtensionMatchesContentType(getFileName(x), getContentType(x)))
            .WithMessage("File extension does not match the declared content type.");
    }
}

public sealed class PresignItemImagesRequestValidator : AbstractValidator<PresignItemImagesRequest>
{
    public PresignItemImagesRequestValidator(MediaUploadLimits limits)
    {
        RuleFor(x => x.Files)
            .NotNull()
            .Must(files => files is { Count: > 0 })
            .WithMessage("At least one image is required.")
            .Must(files => files is null || files.Count <= limits.MaxImagesPerItem)
            .WithMessage($"No more than {limits.MaxImagesPerItem} images can be requested at once.");

        RuleForEach(x => x.Files).ChildRules(file =>
        {
            file.RuleFor(x => x.FileName)
                .NotEmpty()
                .MaximumLength(255)
                .Must(ImageFileRules.IsSafeFileName)
                .WithMessage("File name must not contain a path.");
            file.RuleFor(x => x.ContentType)
                .NotEmpty()
                .Must(ImageFileRules.AllowedContentTypes.Contains)
                .WithMessage("Only image/jpeg, image/png, and image/webp are allowed.");
            file.RuleFor(x => x.SizeBytes)
                .GreaterThan(0)
                .LessThanOrEqualTo(limits.MaxFileSizeBytes);
            file.RuleFor(x => x).Must(f => ImageFileRules.ExtensionMatchesContentType(f.FileName, f.ContentType))
                .WithMessage("File extension does not match the declared content type.");
        });
    }
}

public sealed class PresignAvatarRequestValidator : AbstractValidator<PresignAvatarRequest>
{
    public PresignAvatarRequestValidator(MediaUploadLimits limits)
    {
        ImageFileRules.ApplySingleImageRules(
            this,
            x => x.FileName,
            x => x.ContentType,
            x => x.SizeBytes,
            limits.MaxAvatarSizeBytes,
            $"Avatar must be at most {limits.MaxAvatarSizeBytes / (1024 * 1024)} MB.");
    }
}

public sealed class PresignChatImageRequestValidator : AbstractValidator<PresignChatImageRequest>
{
    public PresignChatImageRequestValidator(MediaUploadLimits limits)
    {
        ImageFileRules.ApplySingleImageRules(
            this,
            x => x.FileName,
            x => x.ContentType,
            x => x.SizeBytes,
            limits.MaxFileSizeBytes,
            $"Image must be at most {limits.MaxFileSizeBytes / (1024 * 1024)} MB.");
    }
}

public sealed class ConfirmChatImageRequestValidator : AbstractValidator<ConfirmChatImageRequest>
{
    public ConfirmChatImageRequestValidator()
    {
        RuleFor(x => x.ObjectKey).NotEmpty().MaximumLength(512);
    }
}

public sealed class ConfirmAvatarRequestValidator : AbstractValidator<ConfirmAvatarRequest>
{
    public ConfirmAvatarRequestValidator()
    {
        RuleFor(x => x.ObjectKey).NotEmpty().MaximumLength(512);
    }
}

public sealed class ConfirmItemImagesRequestValidator : AbstractValidator<ConfirmItemImagesRequest>
{
    public ConfirmItemImagesRequestValidator(MediaUploadLimits limits)
    {
        RuleFor(x => x.ObjectKeys)
            .NotNull()
            .Must(keys => keys is { Count: > 0 })
            .WithMessage("At least one object key is required.")
            .Must(keys => keys is null || keys.Count <= limits.MaxImagesPerItem)
            .WithMessage($"No more than {limits.MaxImagesPerItem} images can be confirmed at once.")
            .Must(keys => keys is null || keys.Distinct(StringComparer.Ordinal).Count() == keys.Count)
            .WithMessage("Object keys must be unique.");

        RuleForEach(x => x.ObjectKeys)
            .NotEmpty()
            .MaximumLength(512);
    }
}
