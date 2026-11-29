using FluentValidation;
using StudentFleaMarket.Application.DTOs.Items;

namespace StudentFleaMarket.Application.DTOs.Moderator;

public class ModeratorDashboardDto
{
    public int PendingItemsCount { get; init; }
    public int ApprovedItemsCount { get; init; }
    public int RejectedItemsCount { get; init; }
    public int PendingSellersCount { get; init; }
    public int OpenSupportThreadsCount { get; init; }
    public int InProgressSupportThreadsCount { get; init; }
    public int MyAssignedSupportCount { get; init; }
}

public class ModerationQueueItemDto
{
    public Guid Id { get; init; }
    public string Title { get; init; } = null!;
    public string Slug { get; init; } = null!;
    public string ItemCode { get; init; } = null!;
    public string? Description { get; init; }
    public string? Color { get; init; }
    public int Quantity { get; init; }
    public decimal Price { get; init; }
    public int Condition { get; init; }
    public string ConditionName { get; init; } = null!;
    public bool IsExchangeEnabled { get; init; }
    public string Location { get; init; } = null!;
    public int Status { get; init; }
    public string StatusName { get; init; } = null!;
    public int CategoryId { get; init; }
    public string CategoryName { get; init; } = null!;
    public string CategorySlug { get; init; } = null!;
    public Guid SellerId { get; init; }
    public string SellerName { get; init; } = null!;
    public string? SellerEmail { get; init; }
    public string? SellerSchool { get; init; }
    public List<ItemImageDto> Images { get; init; } = new();
    public string? RejectionReason { get; init; }
    public Guid? ReviewedByUserId { get; init; }
    public string? ReviewedByName { get; init; }
    public DateTime? ReviewedAt { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public class RejectItemRequestDto
{
    public string Reason { get; set; } = null!;
}

public class RejectItemRequestDtoValidator : AbstractValidator<RejectItemRequestDto>
{
    public RejectItemRequestDtoValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Vui lòng nhập lý do từ chối tin đăng.")
            .MinimumLength(5).WithMessage("Lý do từ chối phải có ít nhất 5 ký tự.")
            .MaximumLength(500).WithMessage("Lý do từ chối tối đa 500 ký tự.");
    }
}
