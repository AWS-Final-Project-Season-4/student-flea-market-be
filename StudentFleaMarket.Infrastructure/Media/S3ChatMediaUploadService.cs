using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.EntityFrameworkCore;
using StudentFleaMarket.Application.Common.Exceptions;
using StudentFleaMarket.Application.Media;
using StudentFleaMarket.Infrastructure.Persistence;

namespace StudentFleaMarket.Infrastructure.Media;

/// <summary>
/// Upload ảnh minh chứng / bill chuyển khoản trong chat qua cùng pipeline S3 + Lambda ImageProcessor:
/// browser → presigned POST → <c>raw/users/{userId}/items/{conversationId}/{uploadId}.{ext}</c> (private)
/// → Lambda ImageProcessor giữ nguyên tỷ lệ (không cắt vuông) → <c>processed/items/{conversationId}/{uploadId}/{large|thumbnail}.webp</c>.
/// </summary>
internal sealed class S3ChatMediaUploadService(
    AppDbContext dbContext,
    IAmazonS3 s3,
    MediaStorageOptions options,
    MediaUploadLimits limits) : IChatMediaUploadService
{
    public async Task<PresignedImageUploadDto> CreatePresignedUploadAsync(
        Guid userId,
        Guid conversationId,
        PresignChatImageRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedParticipantAsync(userId, conversationId, cancellationToken);

        var uploadId = Guid.NewGuid();
        var objectKey = MediaUploadRules.CreateObjectKey(userId, conversationId, uploadId, request.ContentType);
        var expiresAt = MediaUploadRules.CalculateExpiry(DateTime.UtcNow, options.PresignedUrlExpiryMinutes);

        var presignedRequest = new CreatePresignedPostRequest
        {
            BucketName = options.BucketName,
            Key = objectKey,
            Expires = expiresAt
        };
        presignedRequest.Fields["Content-Type"] = request.ContentType;
        presignedRequest.Conditions.Add(S3PostCondition.ContentLengthRange(request.SizeBytes, request.SizeBytes));

        var presignedPost = await s3.CreatePresignedPostAsync(presignedRequest);
        var processedBaseUrl = $"{MediaUrls.Root(options)}/{MediaUploadRules.ProcessedPrefix(conversationId, uploadId)}/";

        return new PresignedImageUploadDto(
            uploadId,
            objectKey,
            presignedPost.Url,
            "POST",
            presignedPost.Fields,
            request.SizeBytes,
            expiresAt,
            processedBaseUrl);
    }

    public async Task<ConfirmedChatImageDto> ConfirmUploadAsync(
        Guid userId,
        Guid conversationId,
        ConfirmChatImageRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedParticipantAsync(userId, conversationId, cancellationToken);
        var objectKey = request.ObjectKey?.Trim() ?? string.Empty;
        var imageUrl = await ValidateAndBuildImageUrlAsync(userId, conversationId, objectKey, cancellationToken);
        MediaUploadRules.TryParseRawObjectKey(objectKey, userId, conversationId, out var uploadId);

        var thumbnailUrl = $"{MediaUrls.Root(options)}/{MediaUploadRules.ProcessedPrefix(conversationId, uploadId)}/thumbnail.webp";
        return new ConfirmedChatImageDto(uploadId, objectKey, imageUrl, thumbnailUrl);
    }

    public async Task<string> VerifyAndResolveAttachmentUrlAsync(
        Guid userId,
        Guid conversationId,
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedParticipantAsync(userId, conversationId, cancellationToken);
        return await ValidateAndBuildImageUrlAsync(userId, conversationId, objectKey.Trim(), cancellationToken);
    }

    private async Task<string> ValidateAndBuildImageUrlAsync(
        Guid userId,
        Guid conversationId,
        string objectKey,
        CancellationToken cancellationToken)
    {
        if (!MediaUploadRules.TryParseRawObjectKey(objectKey, userId, conversationId, out var uploadId))
            throw new ValidationException("Object key does not belong to this conversation upload.", "INVALID_OBJECT_KEY");

        await EnsureRawObjectUploadedAsync(objectKey, cancellationToken);
        return $"{MediaUrls.Root(options)}/{MediaUploadRules.ProcessedPrefix(conversationId, uploadId)}/large.webp";
    }

    private async Task EnsureAuthorizedParticipantAsync(
        Guid userId,
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var userStatus = await dbContext.Users.AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => (int?)x.Status)
            .SingleOrDefaultAsync(cancellationToken);

        if (!userStatus.HasValue || userStatus.Value != 1)
            throw new ForbiddenException("Tài khoản của bạn không ở trạng thái hoạt động.", "ACCOUNT_NOT_ACTIVE");

        var conversation = await dbContext.Conversations.AsNoTracking()
            .Where(c => c.Id == conversationId)
            .Select(c => new { c.BuyerId, c.SellerId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy cuộc trò chuyện.", "CONVERSATION_NOT_FOUND");

        if (conversation.BuyerId != userId && conversation.SellerId != userId)
            throw new ForbiddenException("Bạn không có quyền gửi ảnh trong cuộc trò chuyện này.", "NOT_CONVERSATION_PARTICIPANT");
    }

    private async Task EnsureRawObjectUploadedAsync(string objectKey, CancellationToken cancellationToken)
    {
        GetObjectMetadataResponse metadata;
        try
        {
            metadata = await s3.GetObjectMetadataAsync(options.BucketName, objectKey, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new ValidationException("Image has not been uploaded yet.", "UPLOAD_NOT_FOUND");
        }

        if (metadata.ContentLength <= 0 || metadata.ContentLength > limits.MaxFileSizeBytes)
            throw new ValidationException("Uploaded image size is invalid.", "UPLOAD_INVALID_SIZE");
    }
}
