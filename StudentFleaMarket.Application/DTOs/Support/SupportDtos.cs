using FluentValidation;

namespace StudentFleaMarket.Application.DTOs.Support;

public class CreateSupportThreadRequestDto
{
    public string Subject { get; set; } = null!;
    public string Category { get; set; } = "general";
    public string InitialMessage { get; set; } = null!;
}

public class CreateSupportThreadRequestDtoValidator : AbstractValidator<CreateSupportThreadRequestDto>
{
    public CreateSupportThreadRequestDtoValidator()
    {
        RuleFor(x => x.Subject)
            .NotEmpty().WithMessage("Vui lòng nhập tiêu đề cần tư vấn.")
            .MinimumLength(4).WithMessage("Tiêu đề phải có ít nhất 4 ký tự.")
            .MaximumLength(200).WithMessage("Tiêu đề tối đa 200 ký tự.");

        RuleFor(x => x.Category)
            .MaximumLength(50);

        RuleFor(x => x.InitialMessage)
            .NotEmpty().WithMessage("Vui lòng nhập nội dung câu hỏi.")
            .MaximumLength(1500).WithMessage("Nội dung tối đa 1500 ký tự.");
    }
}

public class SendSupportMessageRequestDto
{
    public string Content { get; set; } = null!;
}

public class SendSupportMessageRequestDtoValidator : AbstractValidator<SendSupportMessageRequestDto>
{
    public SendSupportMessageRequestDtoValidator()
    {
        RuleFor(x => x.Content)
            .NotEmpty().WithMessage("Tin nhắn không được để trống.")
            .MaximumLength(1500).WithMessage("Tin nhắn tối đa 1500 ký tự.");
    }
}

public class SupportPartyDto
{
    public Guid Id { get; init; }
    public string FullName { get; init; } = null!;
    public string? Email { get; init; }
    public string? AvatarUrl { get; init; }
    public string? RoleName { get; init; }
}

public class SupportThreadDto
{
    public Guid Id { get; init; }
    public string Subject { get; init; } = null!;
    public string Category { get; init; } = null!;
    public int Status { get; init; }
    public string StatusName { get; init; } = null!;
    public SupportPartyDto Customer { get; init; } = null!;
    public SupportPartyDto? AssignedStaff { get; init; }
    public string? LastMessage { get; init; }
    public DateTime? LastMessageAt { get; init; }
    public int CustomerUnreadCount { get; init; }
    public int StaffUnreadCount { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public DateTime? ResolvedAt { get; init; }
}

public class SupportMessageDto
{
    public Guid Id { get; init; }
    public Guid SupportThreadId { get; init; }
    public Guid SenderId { get; init; }
    public string SenderName { get; init; } = null!;
    public string? SenderAvatarUrl { get; init; }
    public string Content { get; init; } = null!;
    public bool IsFromStaff { get; init; }
    public bool IsRead { get; init; }
    public DateTime SentAt { get; init; }
}
