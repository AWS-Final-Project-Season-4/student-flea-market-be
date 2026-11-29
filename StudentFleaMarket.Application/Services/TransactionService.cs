using Microsoft.EntityFrameworkCore;
using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.Common.Exceptions;
using StudentFleaMarket.Application.Common.Helpers;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Trading;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Application.Services;

/// <summary>
/// Xử lý đơn giao dịch (Transaction) & thanh toán (Payment).
///
/// QUY TẮC NGHIỆP VỤ
/// -----------------
/// 1. Mua trực tiếp (Purchase):
///    - Chỉ mua được tin đăng đang "đang bán" và không phải của chính mình.
///    - Mỗi tin chỉ có 1 đơn đang xử lý tại một thời điểm.
///    - Số tiền mặc định = giá bán của tin đăng.
/// 2. Đổi đồ (Exchange):
///    - Chỉ tạo được từ một yêu cầu đổi đồ đã được ACCEPT.
///    - 1 yêu cầu -> tối đa 1 đơn giao dịch.
///    - Số tiền = AdditionalAmount của yêu cầu (tiền bù chênh lệch).
/// 3. Vòng đời đơn:
///    - Pending (Đang xử lý) -> Completed (Hoàn thành) -> tin đánh dấu "Đã bán".
///    - Pending (Đang xử lý) -> Cancelled (Hủy)        -> tin trở lại "Đang bán".
///    - Chỉ 1 trong 2 bên liên quan được complete / cancel đơn.
/// 4. Thanh toán:
///    - COD (1): trả tiền mặt khi gặp nhận đồ.
///    - BankTransfer (2): chuyển khoản qua QR ngân hàng / cổng thanh toán.
///    - Mỗi đơn có tối đa 1 Payment (quan hệ 1-1).
/// </summary>
public class TransactionService : ITransactionService
{
    private readonly ITransactionRepository _txRepo;
    private readonly IPaymentRepository _paymentRepo;
    private readonly IExchangeRequestRepository _erRepo;
    private readonly IItemRepository _itemRepo;
    private readonly IUserRepository _userRepo;
    private readonly IChatService _chatService;
    private readonly IChatRealtimeNotifier _chatNotifier;
    private readonly ITransactionConfirmationRepository _confirmRepo;

    public TransactionService(
        ITransactionRepository txRepo,
        IPaymentRepository paymentRepo,
        IExchangeRequestRepository erRepo,
        IItemRepository itemRepo,
        IUserRepository userRepo,
        IChatService chatService,
        IChatRealtimeNotifier chatNotifier,
        ITransactionConfirmationRepository confirmRepo)
    {
        _txRepo = txRepo;
        _paymentRepo = paymentRepo;
        _erRepo = erRepo;
        _itemRepo = itemRepo;
        _userRepo = userRepo;
        _chatService = chatService;
        _chatNotifier = chatNotifier;
        _confirmRepo = confirmRepo;
    }

    // =====================================================================
    // CREATE — MUA TRỰC TIẾP
    // =====================================================================
    public async Task<TransactionDto> CreatePurchaseAsync(
        Guid initiatorId,
        CreatePurchaseTransactionDto request,
        CancellationToken ct = default)
    {
        var initiator = await _userRepo.GetByIdAsync(initiatorId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        if (initiator.Role == (int)UserRole.AiService)
            throw new ForbiddenException(
                "Tài khoản dịch vụ AI không được tạo đơn giao dịch.",
                "AI_CANNOT_TRANSACT");

        var item = await _itemRepo.GetByCodeAsync(request.ItemCode, ct)
            ?? throw new NotFoundException(
                $"Không tìm thấy tin đăng có mã \"{ItemCodeHelper.Normalize(request.ItemCode)}\".",
                "ITEM_CODE_NOT_FOUND");

        if (item.SellerId == initiatorId)
            throw new ValidationException(
                "Bạn không thể mua chính tin đăng của mình.",
                "CANNOT_BUY_OWN_ITEM");

        if (item.Status != (int)ItemStatus.Available || item.Quantity <= 0)
            throw new ValidationException(
                "Tin đăng này không còn đang bán.",
                "ITEM_NOT_AVAILABLE");

        var requestedQuantity = request.Quantity > 0 ? request.Quantity : 1;
        if (requestedQuantity > item.Quantity)
            throw new ValidationException(
                $"Số lượng đặt mua vượt quá tồn kho hiện có ({item.Quantity}).",
                "INSUFFICIENT_ITEM_QUANTITY");

        var pendingQty = await _txRepo.GetPendingQuantityForItemAsync(item.Id, ct);
        var availableQty = item.Quantity - pendingQty;
        if (requestedQuantity > availableQty)
        {
            if (item.Quantity <= 1)
                throw new ConflictException(
                    "Tin đăng này đang có một đơn giao dịch khác được xử lý.",
                    "ITEM_ALREADY_HAS_TRANSACTION");

            throw new ConflictException(
                availableQty <= 0
                    ? "Toàn bộ số lượng sản phẩm đang được giữ bởi các đơn giao dịch khác."
                    : $"Chỉ còn {availableQty} sản phẩm khả dụng để đặt mua.",
                "INSUFFICIENT_AVAILABLE_QUANTITY");
        }

        var counterpartyId = item.SellerId;
        var amount = request.Amount ?? (item.Price * requestedQuantity);

        // Tin giá 0 -> giao dịch "nhận miễn phí", không cần Payment.
        var type = item.Price == 0 && request.Amount is null
            ? (int)TransactionType.Free
            : (int)TransactionType.Purchase;

        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            InitiatorId = initiatorId,
            CounterpartyId = counterpartyId,
            ItemId = item.Id,
            ExchangeRequestId = null,
            Type = type,
            Amount = amount,
            Quantity = requestedQuantity,
            Status = (int)TransactionStatus.Pending,
            DeliveryMethod = request.DeliveryMethod,
            MeetingLocation = string.IsNullOrWhiteSpace(request.MeetingLocation)
                ? item.Location
                : request.MeetingLocation.Trim(),
            MeetingLatitude = request.MeetingLatitude,
            MeetingLongitude = request.MeetingLongitude,
            CreatedAt = DateTime.UtcNow
        };

        await _txRepo.AddAsync(transaction, ct);

        // Tạo Payment nếu có tiền (mua trực tiếp có tiền, nhận miễn phí thì không).
        if (type == (int)TransactionType.Purchase)
        {
            await _paymentRepo.AddAsync(new Payment
            {
                Id = Guid.NewGuid(),
                TransactionId = transaction.Id,
                PayerId = initiatorId,
                Amount = amount,
                Method = request.PaymentMethod,
                Status = (int)PaymentStatus.Pending,
                TransactionRef = BuildTransactionRef(transaction.Id),
                CreatedAt = DateTime.UtcNow
            }, ct);
        }

        await _txRepo.SaveChangesAsync(ct);

        var payLabel = type == (int)TransactionType.Free
            ? "Nhận miễn phí (0đ)"
            : $"{amount:N0} đ • {TransactionLabels.PaymentMethodName(request.PaymentMethod)}";
        await PushOrderChatEventAsync(
            transaction,
            initiatorId,
            $"🛒 {initiator.FullName} đã đặt mua \"{item.Title}\" (SL: x{requestedQuantity}, {payLabel}) [{ShortOrderCode(transaction.Id)}].",
            ct);

        return await BuildDtoAsync(transaction.Id, initiatorId, ct);
    }

    // =====================================================================
    // CREATE — HOÀN TẤT ĐỔI ĐỒ
    // =====================================================================
    public async Task<TransactionDto> CreateExchangeAsync(
        Guid initiatorId,
        CreateExchangeTransactionDto request,
        CancellationToken ct = default)
    {
        var initiator = await _userRepo.GetByIdAsync(initiatorId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        if (initiator.Role == (int)UserRole.AiService)
            throw new ForbiddenException(
                "Tài khoản dịch vụ AI không được tạo đơn giao dịch.",
                "AI_CANNOT_TRANSACT");

        var er = await _erRepo.GetDetailAsync(request.ExchangeRequestId, ct)
            ?? throw new NotFoundException("Không tìm thấy yêu cầu đổi đồ.", "EXCHANGE_REQUEST_NOT_FOUND");

        // Chỉ người gửi yêu cầu mới khởi tạo được đơn đổi đồ.
        if (er.RequesterId != initiatorId)
            throw new ForbiddenException(
                "Chỉ người gửi yêu cầu mới có thể khởi tạo đơn đổi đồ.",
                "NOT_EXCHANGE_REQUEST_OWNER");

        if ((ExchangeRequestStatus)er.Status != ExchangeRequestStatus.Accepted)
            throw new ValidationException(
                "Yêu cầu đổi đồ chưa được chấp nhận nên chưa thể tạo đơn giao dịch.",
                "EXCHANGE_REQUEST_NOT_ACCEPTED");

        // 1 yêu cầu -> tối đa 1 đơn.
        if (await _txRepo.GetByExchangeRequestAsync(er.Id, ct) is not null)
            throw new ConflictException(
                "Yêu cầu đổi đồ này đã có đơn giao dịch.",
                "TRANSACTION_ALREADY_EXISTS");

        var requestedItem = er.RequestedItem;

        // Món đồ được nhận phải còn "đang bán".
        if (requestedItem.Status != (int)ItemStatus.Available)
            throw new ValidationException(
                "Món đồ cần nhận không còn đang bán.",
                "ITEM_NOT_AVAILABLE");

        // Món đồ đem đổi phải còn "đang bán".
        if (er.OfferedItem.Status != (int)ItemStatus.Available)
            throw new ValidationException(
                "Món đồ đem đổi không còn đang bán.",
                "OFFERED_ITEM_NOT_AVAILABLE");

        if (await _txRepo.HasPendingTransactionForItemAsync(requestedItem.Id, ct))
            throw new ConflictException(
                "Món đồ này đang có một đơn giao dịch khác được xử lý.",
                "ITEM_ALREADY_HAS_TRANSACTION");

        var amount = request.Amount ?? er.AdditionalAmount;

        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            InitiatorId = initiatorId,
            // Bên còn lại là chủ món đồ được nhận.
            CounterpartyId = requestedItem.SellerId,
            ItemId = requestedItem.Id,
            ExchangeRequestId = er.Id,
            Type = (int)TransactionType.Exchange,
            Amount = amount,
            Status = (int)TransactionStatus.Pending,
            MeetingLocation = string.IsNullOrWhiteSpace(request.MeetingLocation)
    ? requestedItem.Location
    : request.MeetingLocation.Trim(),
MeetingLatitude = request.MeetingLatitude,
MeetingLongitude = request.MeetingLongitude,
CreatedAt = DateTime.UtcNow
        };

        await _txRepo.AddAsync(transaction, ct);

        // Tiền bù chênh lệch = 0 -> không cần Payment.
        if (amount > 0)
        {
            await _paymentRepo.AddAsync(new Payment
            {
                Id = Guid.NewGuid(),
                TransactionId = transaction.Id,
                PayerId = initiatorId,
                Amount = amount,
                Method = request.PaymentMethod,
                Status = (int)PaymentStatus.Pending,
                TransactionRef = BuildTransactionRef(transaction.Id),
                CreatedAt = DateTime.UtcNow
            }, ct);
        }

        await _txRepo.SaveChangesAsync(ct);

        await PushOrderChatEventAsync(
            transaction,
            initiatorId,
            $"🔄 {initiator.FullName} đã tạo đơn ĐỔI ĐỒ cho \"{requestedItem.Title}\" [{ShortOrderCode(transaction.Id)}].",
            ct);

        return await BuildDtoAsync(transaction.Id, initiatorId, ct);
    }

    // =====================================================================
    // GET
    // =====================================================================
    public async Task<TransactionDto> GetByIdAsync(
        Guid transactionId,
        Guid viewerId,
        CancellationToken ct = default)
    {
        await AutoCompleteExpiredAsync(ct);

        var tx = await _txRepo.GetDetailAsync(transactionId, ct)
            ?? throw new NotFoundException("Không tìm thấy đơn giao dịch.", "TRANSACTION_NOT_FOUND");

        EnsureParticipant(tx, viewerId);

        return MapDto(tx, viewerId);
    }

    public async Task<PagedResult<TransactionDto>> ListAsync(
        Guid userId,
        TransactionQueryDto query,
        CancellationToken ct = default)
    {
        await AutoCompleteExpiredAsync(ct);

        var (transactions, total) = await _txRepo.ListForUserAsync(userId, query, ct);

        return new PagedResult<TransactionDto>
        {
            Items = transactions.Select(t => MapDto(t, userId)).ToList(),
            TotalCount = total,
            Page = query.Page < 1 ? 1 : query.Page,
            PageSize = query.PageSize switch
            {
                < 1 => 20,
                > 100 => 100,
                _ => query.PageSize
            }
        };
    }

    // =====================================================================
    // VÒNG ĐỜI ĐƠN
    // =====================================================================
    public async Task<TransactionDto> AcceptAsync(
        Guid userId,
        Guid transactionId,
        AcceptTransactionDto? request,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);
        EnsureParticipant(tx, userId);

        if (tx.CounterpartyId != userId)
            throw new ForbiddenException(
                "Chỉ người bán mới có thể duyệt đơn và chốt địa điểm giao dịch.",
                "ONLY_SELLER_CAN_ACCEPT");

        if ((TransactionStatus)tx.Status != TransactionStatus.Pending)
            throw new ConflictException(
                $"Đơn giao dịch đang ở trạng thái \"{TransactionLabels.StatusName(tx.Status)}\" nên không thể duyệt.",
                "TRANSACTION_NOT_PENDING");

        if (request?.DeliveryMethod.HasValue == true)
            tx.DeliveryMethod = request.DeliveryMethod.Value;

        if (!string.IsNullOrWhiteSpace(request?.MeetingLocation))
        {
            tx.MeetingLocation = request.MeetingLocation.Trim();
            tx.MeetingLatitude = request.MeetingLatitude;
            tx.MeetingLongitude = request.MeetingLongitude;
        }

        if (!string.IsNullOrWhiteSpace(request?.DeliveryCarrier))
            tx.DeliveryCarrier = request.DeliveryCarrier.Trim();

        if (!string.IsNullOrWhiteSpace(request?.TrackingCode))
            tx.TrackingCode = request.TrackingCode.Trim();

        tx.Status = (int)TransactionStatus.Accepted;
        _txRepo.Update(tx);
        await _txRepo.SaveChangesAsync(ct);

        await PushOrderChatEventAsync(
            tx,
            userId,
            $"✅ Người bán đã DUYỆT ĐƠN [{ShortOrderCode(tx.Id)}] ({TransactionLabels.DeliveryMethodName(tx.DeliveryMethod)}). Địa điểm giao nhận: {tx.MeetingLocation}.",
            ct);

        return await BuildDtoAsync(tx.Id, userId, ct);
    }

    public async Task<TransactionDto> StartDeliveryAsync(
        Guid userId,
        Guid transactionId,
        StartDeliveryDto? request,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);
        EnsureParticipant(tx, userId);

        if (tx.CounterpartyId != userId)
            throw new ForbiddenException(
                "Chỉ người bán mới có thể cập nhật trạng thái đang giao.",
                "ONLY_SELLER_CAN_DELIVER");

        if ((TransactionStatus)tx.Status is not (TransactionStatus.Pending or TransactionStatus.Accepted))
            throw new ConflictException(
                $"Đơn giao dịch đang ở trạng thái \"{TransactionLabels.StatusName(tx.Status)}\" nên không thể chuyển sang Đang giao.",
                "TRANSACTION_CANNOT_DELIVER");

        if (!string.IsNullOrWhiteSpace(request?.MeetingLocation))
        {
            tx.MeetingLocation = request.MeetingLocation.Trim();
            tx.MeetingLatitude = request.MeetingLatitude;
            tx.MeetingLongitude = request.MeetingLongitude;
        }

        if (!string.IsNullOrWhiteSpace(request?.DeliveryCarrier))
            tx.DeliveryCarrier = request.DeliveryCarrier.Trim();

        if (!string.IsNullOrWhiteSpace(request?.TrackingCode))
            tx.TrackingCode = request.TrackingCode.Trim();

        tx.Status = (int)TransactionStatus.Delivering;
        tx.AutoCompleteAt = DateTime.UtcNow.AddHours(72);
        _txRepo.Update(tx);
        await _txRepo.SaveChangesAsync(ct);

        var shipExtra = string.IsNullOrWhiteSpace(tx.DeliveryCarrier) && string.IsNullOrWhiteSpace(tx.TrackingCode)
            ? string.Empty
            : $" ({string.Join(" • ", new[] { tx.DeliveryCarrier, tx.TrackingCode }.Where(x => !string.IsNullOrWhiteSpace(x)))})";
        await PushOrderChatEventAsync(
            tx,
            userId,
            $"🚚 Người bán đã chuyển đơn [{ShortOrderCode(tx.Id)}] sang ĐANG GIAO HÀNG{shipExtra}. Hãy kiểm tra & đồng kiểm kỹ khi nhận đồ.",
            ct);

        return await BuildDtoAsync(tx.Id, userId, ct);
    }

    public async Task<TransactionDto> CompleteAsync(
        Guid userId,
        Guid transactionId,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);

        EnsureParticipant(tx, userId);

        if ((TransactionStatus)tx.Status is not (TransactionStatus.Pending or TransactionStatus.Accepted or TransactionStatus.Delivering))
            throw new ConflictException(
                $"Đơn giao dịch đang ở trạng thái \"{TransactionLabels.StatusName(tx.Status)}\" nên không thể hoàn thành.",
                "TRANSACTION_NOT_PENDING");

        // Món đồ phải còn "đang bán" để hoàn tất giao dịch.
        var item = await _itemRepo.GetByIdAsync(tx.ItemId, ct)
            ?? throw new NotFoundException("Không tìm thấy tin đăng.", "ITEM_NOT_FOUND");

        if (item.Status != (int)ItemStatus.Available)
            throw new ValidationException(
                "Tin đăng không còn ở trạng thái đang bán.",
                "ITEM_NOT_AVAILABLE");

        // ---------------------------------------------------------------
        // ĐƠN ĐỔI ĐỒ: BẮT BUỘC CẢ 2 BÊN XÁC NHẬN.
        //
        // Ở Exchange có 2 món đi ngược chiều. Nếu chỉ 1 bên bấm "Hoàn tất"
        // thì bên đó có thể chiếm đoạt món của mình mà không cần gặp mặt —
        // đồng thời tạo ra một đánh giá 5 sao giả. Vì vậy bước "hoàn thành"
        // chỉ được ghi nhận là ĐÃ XÁC NHẬN của 1 bên; đơn chuyển sang
        // AwaitingConfirmation và chờ bên kia xác nhận.
        //
        // Đơn mua trực tiếp / nhận miễn phí không có 2 món nên vẫn hoàn
        // thành ngay 1 bước như cũ.
        // ---------------------------------------------------------------
        if (tx.Type == (int)TransactionType.Exchange)
        {
            // KHÔNG ghi nhận xác nhận ở bước này.
            // Nút "Hoàn tất" chỉ nghĩa là "tôi đã gặp mặt và đồ đúng là của tôi",
            // chưa có gì để đối chiếu mã hàng. Việc xác nhận bàn giao (kèm
            // kiểm tra mã hàng) phải là hành động riêng của MỖI bên qua
            // endpoint /handover — nếu ghi nhận ở đây thì bên bấm "Hoàn tất"
            // sẽ tự động "xác nhận đúng món" mà không hề kiểm tra mã.
            tx.Status = (int)TransactionStatus.AwaitingConfirmation;
            tx.AutoCompleteAt = DateTime.UtcNow.AddHours(48);

            _txRepo.Update(tx);
            await _txRepo.SaveChangesAsync(ct);

            await PushOrderChatEventAsync(
                tx,
                userId,
                $"🤝 Giao dịch đổi đồ [{ShortOrderCode(tx.Id)}] đang chờ bên còn lại xác nhận bàn giao.",
                ct);

            return await BuildDtoAsync(tx.Id, userId, ct);
        }

        tx.Status = (int)TransactionStatus.Completed;
        tx.CompletedAt = DateTime.UtcNow;
        tx.AutoCompleteAt = null;

        _txRepo.Update(tx);
        await _txRepo.SaveChangesAsync(ct);

        await MarkPaymentPaidIfPendingAsync(tx.Id, ct);

        // Đánh dấu tin đã bán + đính chính tên chủ tin (đổi chủ khi đổi đồ).
        await MarkItemSoldAsync(item, tx, ct);

        // Với đơn đổi đồ: món đồ đem đổi cũng chuyển sang "đã bán"
        // (đã trao đổi xong -> không còn trên sàn).
        if (tx.ExchangeRequestId.HasValue)
        {
            var er = await _erRepo.GetDetailAsync(tx.ExchangeRequestId.Value, ct);
            if (er?.OfferedItem is not null)
            {
                var offered = await _itemRepo.GetByIdAsync(er.OfferedItem.Id, ct);
                if (offered is not null && offered.Status == (int)ItemStatus.Available)
                {
                    offered.Status = (int)ItemStatus.Sold;
                    offered.UpdatedAt = DateTime.UtcNow;
                    _itemRepo.Update(offered);
                    await _itemRepo.SaveChangesAsync(ct);
                }
            }
        }

        await PushOrderChatEventAsync(
            tx,
            userId,
            $"🎉 Giao dịch [{ShortOrderCode(tx.Id)}] cho \"{item.Title}\" đã HOÀN THÀNH.",
            ct);

        return await BuildDtoAsync(tx.Id, userId, ct);
    }

    // =====================================================================
    // XÁC NHẬN BÀN GIAO & ĐỒNG KIỂM (Purchase COD & Exchange)
    // =====================================================================
    public async Task<HandoverConfirmationDto> ConfirmHandoverAsync(
        Guid userId,
        Guid transactionId,
        ConfirmHandoverDto? request,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);

        EnsureParticipant(tx, userId);

        if ((TransactionStatus)tx.Status is not (
            TransactionStatus.Pending
            or TransactionStatus.Accepted
            or TransactionStatus.Delivering
            or TransactionStatus.AwaitingConfirmation))
            throw new ConflictException(
                $"Đơn giao dịch đang ở trạng thái \"{TransactionLabels.StatusName(tx.Status)}\" nên không thể xác nhận.",
                "TRANSACTION_NOT_PENDING");

        var expectedItem = await ResolveExpectedReceivedItemAsync(tx, userId, ct)
            ?? throw new NotFoundException("Không tìm thấy tin đăng.", "ITEM_NOT_FOUND");

        // Bên đã xác nhận rồi thì không xác nhận lại được (chống sửa nhiều lần).
        var existing = await _confirmRepo.GetByTransactionAndUserAsync(tx.Id, userId, ct);
        if (existing is not null)
            throw new ConflictException(
                "Bạn đã xác nhận giao dịch này rồi.",
                "ALREADY_CONFIRMED_HANDOVER");

        var receivedOk = request?.ItemReceivedOk ?? true;
        var cleanNote = string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();
        var enteredCode = string.IsNullOrWhiteSpace(request?.ItemCodeVerified)
            ? null
            : ItemCodeHelper.Normalize(request.ItemCodeVerified);

        // Nếu Buyer từ chối nhận hàng sau đồng kiểm (Purchase / Free):
        if (!receivedOk && tx.Type != (int)TransactionType.Exchange)
        {
            if (tx.InitiatorId != userId)
                throw new ForbiddenException(
                    "Chỉ người mua mới có thể từ chối nhận hàng khi đồng kiểm.",
                    "ONLY_BUYER_CAN_REJECT_INSPECTION");

            await RecordConfirmationAsync(tx, userId, false, enteredCode, cleanNote, ct);

            var existingPayment = await _paymentRepo.GetByTransactionAsync(tx.Id, ct);
            var requiresRefund = existingPayment is not null &&
                (existingPayment.Status == (int)PaymentStatus.Paid || existingPayment.Status == (int)PaymentStatus.RefundPending);

            if (requiresRefund)
            {
                // Đã thanh toán trước -> BẮT BUỘC giữ đơn ở PendingRefund và khóa hàng cho đến khi hoàn tiền xong 2 chiều.
                tx.InspectionNote = cleanNote ?? "Không đạt yêu cầu khi đồng kiểm — đang chờ hoàn tiền.";
                tx.Status = (int)TransactionStatus.PendingRefund;
                tx.CancelledAt = null;
                tx.CancelReason = tx.InspectionNote;
                tx.AutoCompleteAt = null;
                _txRepo.Update(tx);
                await _txRepo.SaveChangesAsync(ct);

                var trackedPayment = await _paymentRepo.GetByIdAsync(existingPayment!.Id, ct);
                if (trackedPayment is not null)
                {
                    trackedPayment.Status = (int)PaymentStatus.RefundPending;
                    _paymentRepo.Update(trackedPayment);
                    await _paymentRepo.SaveChangesAsync(ct);
                }

                await PushOrderChatEventAsync(
                    tx,
                    userId,
                    $"⚠️ Người mua đã TỪ CHỐI ĐỒNG KIỂM [{ShortOrderCode(tx.Id)}] và yêu cầu hoàn tiền ({tx.Amount:N0} đ). Lý do: \"{tx.InspectionNote}\". Sản phẩm tạm khóa bán lại cho đến khi hoàn tất hoàn tiền.",
                    ct);
            }
            else
            {
                tx.InspectionNote = cleanNote ?? "Không đạt yêu cầu khi đồng kiểm.";
                tx.Status = (int)TransactionStatus.Rejected;
                tx.CancelledAt = DateTime.UtcNow;
                tx.CancelReason = tx.InspectionNote;
                tx.AutoCompleteAt = null;
                _txRepo.Update(tx);
                await _txRepo.SaveChangesAsync(ct);

                await PushOrderChatEventAsync(
                    tx,
                    userId,
                    $"❌ Người mua đã TỪ CHỐI ĐỒNG KIỂM [{ShortOrderCode(tx.Id)}]. Lý do: \"{tx.InspectionNote}\". Giao dịch đã đóng.",
                    ct);
            }

            return await BuildHandoverDtoAsync(tx.Id, userId, ct);
        }

        // Đối chiếu mã hàng — phát hiện tráo hàng ngay tại chỗ.
        if (enteredCode is not null)
        {
            var codeMatched = string.Equals(enteredCode, expectedItem.ItemCode, StringComparison.OrdinalIgnoreCase);

            if (!codeMatched && receivedOk)
                throw new ValidationException(
                    $"Mã hàng bạn nhập (\"{enteredCode}\") không khớp với món đồ đáng lẽ được nhận " +
                    $"(\"{expectedItem.ItemCode}\"). Có thể bạn đã nhận nhầm món hoặc bị giao sai hàng. " +
                    "Vui lòng đánh dấu từ chối nhận nếu hàng không đúng.",
                    "ITEM_CODE_MISMATCH");
        }

        await RecordConfirmationAsync(tx, userId, receivedOk, enteredCode, cleanNote, ct);

        // Đếm số bên đã xác nhận -> quyết định đơn hoàn thành hay chờ.
        var confirmations = await _confirmRepo.GetByTransactionAsync(tx.Id, ct);
        var confirmedCount = confirmations.Count;

        if (confirmedCount >= 2)
        {
            // Cả 2 bên đã xác nhận (đồng kiểm OK + nhận đủ tiền/hàng) -> hoàn thành thật sự.
            tx.Status = (int)TransactionStatus.Completed;
            tx.CompletedAt = DateTime.UtcNow;
            tx.AutoCompleteAt = null;
            if (!string.IsNullOrWhiteSpace(cleanNote))
                tx.InspectionNote = cleanNote;

            _txRepo.Update(tx);
            await _txRepo.SaveChangesAsync(ct);

            await MarkPaymentPaidIfPendingAsync(tx.Id, ct);

            var item = await _itemRepo.GetByIdAsync(tx.ItemId, ct);
            if (item is not null)
                await MarkItemSoldAsync(item, tx, ct);

            // Món đồ đem đổi cũng chuyển sang "đã bán".
            if (tx.ExchangeRequestId.HasValue)
            {
                var er = await _erRepo.GetDetailAsync(tx.ExchangeRequestId.Value, ct);
                if (er?.OfferedItem is not null)
                {
                    var offered = await _itemRepo.GetByIdAsync(er.OfferedItem.Id, ct);
                    if (offered is not null && offered.Status == (int)ItemStatus.Available)
                    {
                        offered.Status = (int)ItemStatus.Sold;
                        offered.UpdatedAt = DateTime.UtcNow;
                        _itemRepo.Update(offered);
                        await _itemRepo.SaveChangesAsync(ct);
                    }
                }
            }

            var actor = userId == tx.InitiatorId ? tx.Initiator : tx.Counterparty;

            await PushOrderChatEventAsync(
                tx,
                userId,
                $"🎉 Cả hai bên đã đồng kiểm & xác nhận [{ShortOrderCode(tx.Id)}] cùng {actor?.FullName ?? "đối tác"}. Giao dịch hoàn thành!",
                ct);
        }
        else
        {
            // Chỉ 1 bên xác nhận -> chờ bên kia xác nhận hoàn tất (hết 48h không phản hồi tự Done).
            tx.Status = (int)TransactionStatus.AwaitingConfirmation;
            tx.AutoCompleteAt = DateTime.UtcNow.AddHours(48);
            if (!string.IsNullOrWhiteSpace(cleanNote))
                tx.InspectionNote = cleanNote;
            _txRepo.Update(tx);
            await _txRepo.SaveChangesAsync(ct);

            var actor = userId == tx.InitiatorId ? tx.Initiator : tx.Counterparty;

            await PushOrderChatEventAsync(
                tx,
                userId,
                $"🛡️ {actor?.FullName ?? "Đối tác"} đã xác nhận đồng kiểm [{ShortOrderCode(tx.Id)}]. Vui lòng xác nhận nốt để hoàn tất đơn.",
                ct);
        }

        return await BuildHandoverDtoAsync(tx.Id, userId, ct);
    }

    public async Task<HandoverConfirmationDto> GetHandoverStatusAsync(
        Guid userId,
        Guid transactionId,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);

        EnsureParticipant(tx, userId);

        return await BuildHandoverDtoAsync(tx.Id, userId, ct);
    }

    /// <summary>
    /// Ghi nhận xác nhận của một bên vào bảng TransactionConfirmations.
    /// </summary>
    private async Task RecordConfirmationAsync(
        Transaction tx,
        Guid userId,
        bool? itemReceivedOk,
        string? itemCodeVerified,
        string? note,
        CancellationToken ct)
    {
        var confirmation = new TransactionConfirmation
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            UserId = userId,
            ConfirmedAt = DateTime.UtcNow,
            ItemReceivedOk = itemReceivedOk ?? true,
            ItemCodeVerified = itemCodeVerified,
            Note = note
        };

        await _confirmRepo.AddAsync(confirmation, ct);
        await _confirmRepo.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Xác định món đồ mà bên <paramref name="userId"/> ĐÁNG LẼ phải nhận.
    ///
    /// Đơn Exchange có 2 món đi ngược chiều:
    ///   - tx.Item     = món của bên kia mang đến cho mình.
    ///   - OfferedItem = món của chính mình mang đến cho bên kia.
    ///
    /// Nên:
    ///   - Bên nhận yêu cầu (chủ RequestedItem) đáng lẽ nhận OfferedItem
    ///     (món của người gửi yêu cầu mang đến).
    ///   - Bên gửi yêu cầu đáng lẽ nhận RequestedItem (tx.Item).
    ///
    /// Nếu cả 2 bên dùng chung tx.Item thì mã hàng luôn khớp với chính món
    /// mình mang đi -> mất hết tác dụng phát hiện tráo hàng.
    /// </summary>
    private async Task<Item?> ResolveExpectedReceivedItemAsync(
        Transaction tx,
        Guid userId,
        CancellationToken ct)
    {
        if (tx.Type != (int)TransactionType.Exchange || !tx.ExchangeRequestId.HasValue)
        {
            // Đơn mua trực tiếp: chỉ có 1 món, và người mua là người nhận.
            return await _itemRepo.GetByIdAsync(tx.ItemId, ct);
        }

        var er = await _erRepo.GetDetailAsync(tx.ExchangeRequestId.Value, ct);
        if (er is null)
            return await _itemRepo.GetByIdAsync(tx.ItemId, ct);

        var offeredItem = er.OfferedItem;

        // Người gửi yêu cầu mang món của mình (OfferedItem) đến cho bên kia,
        // nên họ đáng lẽ phải nhận món của bên kia (RequestedItem = tx.Item).
        if (er.RequesterId == userId)
            return await _itemRepo.GetByIdAsync(tx.ItemId, ct);

        // Bên nhận yêu cầu mang món của bên kia (RequestedItem) đến,
        // nên họ đáng lẽ phải nhận OfferedItem.
        return offeredItem is null
            ? await _itemRepo.GetByIdAsync(tx.ItemId, ct)
            : await _itemRepo.GetByIdAsync(offeredItem.Id, ct);
    }

    private async Task<HandoverConfirmationDto> BuildHandoverDtoAsync(
        Guid transactionId,
        Guid viewerId,
        CancellationToken ct)
    {
        var tx = await _txRepo.GetDetailAsync(transactionId, ct)
            ?? throw new NotFoundException("Không tìm thấy đơn giao dịch.", "TRANSACTION_NOT_FOUND");

        var confirmations = await _confirmRepo.GetByTransactionAsync(tx.Id, ct);

        var myConfirmation = confirmations.FirstOrDefault(c => c.UserId == viewerId);

        var expectedItem = await ResolveExpectedReceivedItemAsync(tx, viewerId, ct);

        bool? codeMatched = null;
        if (myConfirmation?.ItemCodeVerified is not null && expectedItem is not null)
            codeMatched = string.Equals(
                myConfirmation.ItemCodeVerified,
                expectedItem.ItemCode,
                StringComparison.OrdinalIgnoreCase);

        var isCompleted = (TransactionStatus)tx.Status == TransactionStatus.Completed;

        string? suggestion = null;
        if ((TransactionStatus)tx.Status == TransactionStatus.PendingRefund)
            suggestion = "Đơn đang chờ hoàn tiền. Sản phẩm được tạm khóa cho tới khi người mua xác nhận đã nhận đủ tiền hoàn.";
        else if (myConfirmation is not null && !myConfirmation.ItemReceivedOk)
            suggestion = "Bạn đã đánh dấu món nhận được không đúng. Hãy gửi báo cáo để nhân viên xử lý.";
        else if (myConfirmation is null && !isCompleted)
            suggestion = "Hãy xác nhận bàn giao để hoàn tất giao dịch.";
        else if (isCompleted)
            suggestion = "Giao dịch đã hoàn thành. Hai bên có thể đánh giá nhau.";

        return new HandoverConfirmationDto
        {
            TransactionId = tx.Id,
            Status = tx.Status,
            StatusName = TransactionLabels.StatusName(tx.Status),
            ConfirmedCount = confirmations.Count,
            RequiredCount = 2,
            IsCompleted = isCompleted,
            ItemCodeMatched = codeMatched,
            ExpectedItemCode = expectedItem?.ItemCode,
            Suggestion = suggestion
        };
    }

    public async Task<TransactionDto> CancelAsync(
        Guid userId,
        Guid transactionId,
        CancelTransactionDto? request,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);

        EnsureParticipant(tx, userId);

        if ((TransactionStatus)tx.Status is not (TransactionStatus.Pending or TransactionStatus.Accepted or TransactionStatus.Delivering))
            throw new ConflictException(
                $"Đơn giao dịch đang ở trạng thái \"{TransactionLabels.StatusName(tx.Status)}\" nên không thể hủy.",
                "TRANSACTION_NOT_PENDING");

        var reason = string.IsNullOrWhiteSpace(request?.Reason) ? null : request.Reason.Trim();
        var payment = await _paymentRepo.GetByTransactionAsync(tx.Id, ct);
        var hasPaidBeforeCancel = payment is not null &&
            (payment.Status == (int)PaymentStatus.Paid || payment.Status == (int)PaymentStatus.RefundPending);

        if (hasPaidBeforeCancel)
        {
            // Đã có xác nhận thanh toán trước -> đưa sang PendingRefund để giữ khóa sản phẩm tới khi hoàn tiền xong.
            tx.Status = (int)TransactionStatus.PendingRefund;
            tx.CancelledAt = null;
            tx.CancelReason = reason ?? "Hủy đơn sau khi đã thanh toán — chờ hoàn tiền.";
            tx.AutoCompleteAt = null;
            _txRepo.Update(tx);
            await _txRepo.SaveChangesAsync(ct);

            var trackedPayment = await _paymentRepo.GetByIdAsync(payment!.Id, ct);
            if (trackedPayment is not null)
            {
                trackedPayment.Status = (int)PaymentStatus.RefundPending;
                _paymentRepo.Update(trackedPayment);
                await _paymentRepo.SaveChangesAsync(ct);
            }

            await PushOrderChatEventAsync(
                tx,
                userId,
                $"⚠️ Đơn [{ShortOrderCode(tx.Id)}] đã hủy sau khi thanh toán — chuyển sang CHỜ HOÀN TIỀN ({tx.Amount:N0} đ). Sản phẩm tạm khóa cho tới khi hoàn tiền xong.",
                ct);
        }
        else
        {
            tx.Status = (int)TransactionStatus.Cancelled;
            tx.CancelledAt = DateTime.UtcNow;
            tx.CancelReason = reason;
            tx.AutoCompleteAt = null;
            _txRepo.Update(tx);
            await _txRepo.SaveChangesAsync(ct);

            var actorName = (userId == tx.InitiatorId ? tx.Initiator?.FullName : tx.Counterparty?.FullName) ?? "Người dùng";
            var reasonText = string.IsNullOrWhiteSpace(reason) ? string.Empty : $" Lý do: \"{reason}\".";
            await PushOrderChatEventAsync(
                tx,
                userId,
                $"🚫 {actorName} đã HỦY ĐƠN [{ShortOrderCode(tx.Id)}].{reasonText}",
                ct);
        }

        return await BuildDtoAsync(tx.Id, userId, ct);
    }

    // =====================================================================
    // HOÀN TIỀN 2 CHIỀU KHI BỊ TỪ CHỐI ĐỒNG KIỂM / HỦY SAU KHI ĐÃ TRẢ TIỀN
    // =====================================================================
    public async Task<TransactionDto> SubmitRefundAsync(
        Guid userId,
        Guid transactionId,
        SubmitRefundDto? request,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);
        EnsureParticipant(tx, userId);

        if (tx.CounterpartyId != userId)
            throw new ForbiddenException(
                "Chỉ người bán mới có thể xác nhận đã chuyển tiền hoàn.",
                "ONLY_SELLER_CAN_SUBMIT_REFUND");

        if ((TransactionStatus)tx.Status != TransactionStatus.PendingRefund)
            throw new ConflictException(
                "Đơn giao dịch không ở trạng thái chờ hoàn tiền.",
                "TRANSACTION_NOT_PENDING_REFUND");

        var payment = await _paymentRepo.GetByTransactionAsync(tx.Id, ct)
            ?? throw new NotFoundException("Không tìm thấy thông tin thanh toán để hoàn tiền.", "PAYMENT_NOT_FOUND");

        var trackedPayment = await _paymentRepo.GetByIdAsync(payment.Id, ct)
            ?? throw new NotFoundException("Không tìm thấy thông tin thanh toán.", "PAYMENT_NOT_FOUND");

        trackedPayment.Status = (int)PaymentStatus.RefundPending;
        trackedPayment.RefundSubmittedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request?.ProofImageUrl))
            trackedPayment.RefundProofImageUrl = request.ProofImageUrl.Trim();
        if (!string.IsNullOrWhiteSpace(request?.Note))
            trackedPayment.RefundNote = request.Note.Trim();

        _paymentRepo.Update(trackedPayment);
        await _paymentRepo.SaveChangesAsync(ct);

        var noteText = string.IsNullOrWhiteSpace(trackedPayment.RefundNote)
            ? string.Empty
            : $" Ghi chú: \"{trackedPayment.RefundNote}\".";
        await PushOrderChatEventAsync(
            tx,
            userId,
            $"💸 Người bán đã gửi xác nhận CHUYỂN TIỀN HOÀN cho [{ShortOrderCode(tx.Id)}] ({tx.Amount:N0} đ).{noteText} Người mua vui lòng kiểm tra tài khoản và bấm 'Xác nhận đã nhận tiền hoàn'.",
            ct);

        return await BuildDtoAsync(tx.Id, userId, ct);
    }

    public async Task<TransactionDto> ConfirmRefundReceivedAsync(
        Guid userId,
        Guid transactionId,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);
        EnsureParticipant(tx, userId);

        if (tx.InitiatorId != userId)
            throw new ForbiddenException(
                "Chỉ người mua mới có thể xác nhận đã nhận đủ tiền hoàn.",
                "ONLY_BUYER_CAN_CONFIRM_REFUND");

        if ((TransactionStatus)tx.Status != TransactionStatus.PendingRefund)
            throw new ConflictException(
                "Đơn giao dịch không ở trạng thái chờ hoàn tiền.",
                "TRANSACTION_NOT_PENDING_REFUND");

        tx.Status = (int)TransactionStatus.Rejected;
        tx.CancelledAt = DateTime.UtcNow;
        tx.AutoCompleteAt = null;
        _txRepo.Update(tx);
        await _txRepo.SaveChangesAsync(ct);

        var payment = await _paymentRepo.GetByTransactionAsync(tx.Id, ct);
        if (payment is not null)
        {
            var trackedPayment = await _paymentRepo.GetByIdAsync(payment.Id, ct);
            if (trackedPayment is not null)
            {
                trackedPayment.Status = (int)PaymentStatus.Refunded;
                trackedPayment.RefundedAt = DateTime.UtcNow;
                _paymentRepo.Update(trackedPayment);
                await _paymentRepo.SaveChangesAsync(ct);
            }
        }

        await PushOrderChatEventAsync(
            tx,
            userId,
            $"✅ Người mua đã xác nhận NHẬN ĐỦ TIỀN HOÀN cho [{ShortOrderCode(tx.Id)}]. Giao dịch đã đóng hoàn tất và sản phẩm đã được mở bán lại trên sàn.",
            ct);

        return await BuildDtoAsync(tx.Id, userId, ct);
    }

    // =====================================================================
    // THANH TOÁN
    // =====================================================================
    public async Task<PaymentDto> ConfirmPaymentAsync(
        Guid userId,
        Guid transactionId,
        ConfirmPaymentDto? request,
        CancellationToken ct = default)
    {
        var tx = await GetTrackedAsync(transactionId, ct);

        EnsureParticipant(tx, userId);

        // Chỉ bên trả tiền mới xác nhận được.
        if (tx.InitiatorId != userId)
            throw new ForbiddenException(
                "Chỉ người trả tiền mới có thể xác nhận thanh toán.",
                "NOT_PAYMENT_PAYER");

        if ((TransactionStatus)tx.Status is not (
            TransactionStatus.Pending
            or TransactionStatus.Accepted
            or TransactionStatus.Delivering
            or TransactionStatus.AwaitingConfirmation))
            throw new ConflictException(
                $"Đơn giao dịch đang ở trạng thái \"{TransactionLabels.StatusName(tx.Status)}\" nên không thể xác nhận thanh toán.",
                "TRANSACTION_NOT_PENDING");

        var payment = await _paymentRepo.GetByTransactionAsync(tx.Id, ct)
            ?? throw new NotFoundException("Đơn giao dịch này không có thông tin thanh toán.", "PAYMENT_NOT_FOUND");

        var hasProofImage = !string.IsNullOrWhiteSpace(request?.ProofImageUrl);
        if (payment.Status == (int)PaymentStatus.Paid && !hasProofImage)
            throw new ConflictException(
                "Giao dịch này đã được đánh dấu thanh toán rồi.",
                "PAYMENT_ALREADY_PAID");

        var trackedPayment = await _paymentRepo.GetByIdAsync(payment.Id, ct)
            ?? throw new NotFoundException("Không tìm thấy thông tin thanh toán.", "PAYMENT_NOT_FOUND");

        trackedPayment.Status = (int)PaymentStatus.Paid;
        trackedPayment.PaidAt ??= DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(request?.TransactionRef))
            trackedPayment.TransactionRef = request.TransactionRef.Trim();

        if (hasProofImage)
            trackedPayment.ProofImageUrl = request!.ProofImageUrl!.Trim();

        var payerName = tx.Initiator?.FullName ?? "";

        _paymentRepo.Update(trackedPayment);
        await _paymentRepo.SaveChangesAsync(ct);

        // Đơn vẫn giữ trạng thái "Đang xử lý" — người mua xác nhận thanh toán
        // chưa đồng nghĩa giao dịch đã xong. Chỉ khi bên kia bấm "Hoàn thành"
        // thì đơn mới chuyển sang "Hoàn thành" (Completed) và tin đăng mới
        // được đánh dấu "Đã bán".
        await PushOrderChatEventAsync(
            tx,
            userId,
            $"💳 {payerName} đã báo THANH TOÁN ({tx.Amount:N0} đ) cho [{ShortOrderCode(tx.Id)}]. Người bán vui lòng kiểm tra tài khoản / ảnh chuyển khoản.",
            ct);

        return MapPayment(trackedPayment, payerName);
    }

    public async Task<int> AutoCompleteExpiredAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var expired = await _txRepo.GetExpiredAutoCompleteAsync(now, ct);
        if (expired.Count == 0)
            return 0;

        foreach (var tx in expired)
        {
            tx.Status = (int)TransactionStatus.Completed;
            tx.CompletedAt = now;
            tx.AutoCompleteAt = null;
            if (string.IsNullOrWhiteSpace(tx.InspectionNote))
                tx.InspectionNote = "Hệ thống tự động hoàn tất do quá hạn không có phản hồi.";

            _txRepo.Update(tx);
            await _txRepo.SaveChangesAsync(ct);

            await MarkPaymentPaidIfPendingAsync(tx.Id, ct);

            var item = await _itemRepo.GetByIdAsync(tx.ItemId, ct);
            if (item is not null && item.Status == (int)ItemStatus.Available)
                await MarkItemSoldAsync(item, tx, ct);

            if (tx.ExchangeRequestId.HasValue)
            {
                var er = await _erRepo.GetDetailAsync(tx.ExchangeRequestId.Value, ct);
                if (er?.OfferedItem is not null)
                {
                    var offered = await _itemRepo.GetByIdAsync(er.OfferedItem.Id, ct);
                    if (offered is not null && offered.Status == (int)ItemStatus.Available)
                    {
                        offered.Status = (int)ItemStatus.Sold;
                        offered.UpdatedAt = now;
                        _itemRepo.Update(offered);
                        await _itemRepo.SaveChangesAsync(ct);
                    }
                }
            }

            await PushOrderChatEventAsync(
                tx,
                tx.CounterpartyId,
                $"⏰ Hệ thống đã tự động hoàn tất [{ShortOrderCode(tx.Id)}] do quá thời hạn chờ phản hồi.",
                ct);
        }

        return expired.Count;
    }

    // =====================================================================
    // HELPERS
    // =====================================================================

    private async Task<Transaction> GetTrackedAsync(Guid id, CancellationToken ct)
    {
        var tx = await _txRepo.GetTrackedDetailAsync(id, ct);
        if (tx is null)
            throw new NotFoundException("Không tìm thấy đơn giao dịch.", "TRANSACTION_NOT_FOUND");

        return tx;
    }

    private static void EnsureParticipant(Transaction tx, Guid userId)
    {
        if (tx.InitiatorId != userId && tx.CounterpartyId != userId)
            throw new ForbiddenException(
                "Bạn không có quyền thao tác lên đơn giao dịch này.",
                "NOT_TRANSACTION_PARTICIPANT");
    }

    /// <summary>
    /// Đánh dấu tin đăng "đã bán" khi giao dịch hoàn tất.
    /// Với đơn đổi đồ: món đồ được nhận chuyển sang chủ mới (người gửi yêu cầu)
    /// để giữ đúng ý nghĩa "đã trao đổi xong".
    /// </summary>
    private async Task MarkItemSoldAsync(Item item, Transaction tx, CancellationToken ct)
    {
        var purchasedQty = tx.Quantity > 0 ? tx.Quantity : 1;
        item.Quantity = Math.Max(0, item.Quantity - purchasedQty);
        if (item.Quantity <= 0 || tx.Type == (int)TransactionType.Exchange)
            item.Status = (int)ItemStatus.Sold;
        item.UpdatedAt = DateTime.UtcNow;

        // Đơn đổi đồ: tin đổi chủ sang người gửi yêu cầu (người nhận món này).
        if (tx.Type == (int)TransactionType.Exchange && tx.ExchangeRequestId.HasValue)
        {
            var er = await _erRepo.GetDetailAsync(tx.ExchangeRequestId.Value, ct);
            if (er is not null)
                item.SellerId = er.RequesterId;
        }

        _itemRepo.Update(item);
        await _itemRepo.SaveChangesAsync(ct);
    }
    private async Task MarkPaymentPaidIfPendingAsync(Guid txId, CancellationToken ct)
    {
        var payment = await _paymentRepo.GetByTransactionAsync(txId, ct);
        if (payment is not null && payment.Status != (int)PaymentStatus.Paid)
        {
            var trackedPayment = await _paymentRepo.GetByIdAsync(payment.Id, ct);
            if (trackedPayment is not null)
            {
                trackedPayment.Status = (int)PaymentStatus.Paid;
                trackedPayment.PaidAt = DateTime.UtcNow;
                _paymentRepo.Update(trackedPayment);
                await _paymentRepo.SaveChangesAsync(ct);
            }
        }
    }

    private async Task<TransactionDto> BuildDtoAsync(Guid id, Guid viewerId, CancellationToken ct)
    {
        var tx = await _txRepo.GetDetailAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy đơn giao dịch.", "TRANSACTION_NOT_FOUND");

        return MapDto(tx, viewerId);
    }

    private static TransactionDto MapDto(Transaction tx, Guid viewerId)
    {
        var offeredItem = tx.ExchangeRequest?.OfferedItem;

        return new TransactionDto
        {
            Id = tx.Id,
            Type = tx.Type,
            TypeName = TransactionLabels.TypeName(tx.Type),
            Status = tx.Status,
            StatusName = TransactionLabels.StatusName(tx.Status),
            Initiator = MapParty(tx.Initiator),
            Counterparty = MapParty(tx.Counterparty),
            Item = MapItem(tx.Item),
            OfferedItem = offeredItem is null ? null : MapItem(offeredItem),
            ExchangeRequestId = tx.ExchangeRequestId,
            Amount = tx.Amount,
            Quantity = tx.Quantity,
            MeetingLocation = tx.MeetingLocation,
            MeetingLatitude = tx.MeetingLatitude,
            MeetingLongitude = tx.MeetingLongitude,
            DeliveryMethod = tx.DeliveryMethod,
            DeliveryMethodName = TransactionLabels.DeliveryMethodName(tx.DeliveryMethod),
            DeliveryCarrier = tx.DeliveryCarrier,
            TrackingCode = tx.TrackingCode,
            InspectionNote = tx.InspectionNote,
            AutoCompleteAt = tx.AutoCompleteAt,
            Payment = tx.Payment is null ? null : MapPayment(tx.Payment, tx.Payment.Payer?.FullName ?? ""),
            CreatedAt = tx.CreatedAt,
            CompletedAt = tx.CompletedAt,
            CancelledAt = tx.CancelledAt,
            CancelReason = tx.CancelReason,
            // Cho phép thao tác khi đơn chưa kết thúc (Completed / Cancelled / Rejected).
            CanManage = (tx.Status == (int)TransactionStatus.Pending
                        || tx.Status == (int)TransactionStatus.Accepted
                        || tx.Status == (int)TransactionStatus.Delivering
                        || tx.Status == (int)TransactionStatus.AwaitingConfirmation)
                        && (tx.InitiatorId == viewerId || tx.CounterpartyId == viewerId),
            HasUserConfirmed = tx.Confirmations.Any(c => c.UserId == viewerId),
            ConfirmedCount = tx.Confirmations.Count
        };
    }

    private static TradingPartyDto MapParty(ApplicationUser? user) => new()
    {
        Id = user?.Id ?? Guid.Empty,
        FullName = user?.FullName ?? "",
        AvatarUrl = user?.AvatarUrl,
        PhoneNumber = user?.PhoneNumber
    };

    private static TradingItemDto MapItem(Item? item)
    {
        if (item is null)
            return new TradingItemDto
            {
                Id = Guid.Empty,
                Title = "",
                Slug = "",
                ItemCode = "",
                Location = "",
                SellerId = Guid.Empty,
                SellerName = ""
            };

        var primary = item.Images
            .OrderBy(i => i.IsPrimary ? 0 : 1)
            .ThenBy(i => i.Order)
            .FirstOrDefault();

        return new TradingItemDto
        {
            Id = item.Id,
            Title = item.Title,
            Slug = item.Slug,
            ItemCode = item.ItemCode,
            Price = item.Price,
            PrimaryImageUrl = primary?.ImageUrl,
            Location = item.Location,
            SellerId = item.SellerId,
            SellerName = item.Seller?.FullName ?? ""
        };
    }

    private static PaymentDto MapPayment(Payment payment, string payerName) => new()
    {
        Id = payment.Id,
        Method = payment.Method,
        MethodName = TransactionLabels.PaymentMethodName(payment.Method),
        Status = payment.Status,
        StatusName = TransactionLabels.PaymentStatusName(payment.Status),
        Amount = payment.Amount,
        TransactionRef = payment.TransactionRef,
        PayerId = payment.PayerId,
        PayerName = payerName,
        ProofImageUrl = payment.ProofImageUrl,
        PaidAt = payment.PaidAt,
        RefundProofImageUrl = payment.RefundProofImageUrl,
        RefundNote = payment.RefundNote,
        RefundSubmittedAt = payment.RefundSubmittedAt,
        RefundedAt = payment.RefundedAt,
        CreatedAt = payment.CreatedAt
    };

    /// <summary>
    /// Sinh mã tham chiếu giao dịch để đối soát khi chuyển khoản.
    /// </summary>
    private static string BuildTransactionRef(Guid transactionId)
        => $"SFM-{transactionId.ToString("N")[..10].ToUpperInvariant()}";

    private static string ShortOrderCode(Guid transactionId)
        => $"SFM #{transactionId.ToString("N")[..8].ToUpperInvariant()}";

    private async Task PushOrderChatEventAsync(
        Transaction tx,
        Guid actorUserId,
        string content,
        CancellationToken ct)
    {
        try
        {
            var evt = await _chatService.PostSystemOrderMessageAsync(
                tx.ItemId,
                tx.InitiatorId,
                actorUserId,
                tx.Id,
                content,
                ct);

            if (evt is not null)
                await _chatNotifier.BroadcastOrderMessageAsync(evt, ct);
        }
        catch (Exception)
        {
            // Bỏ qua — lỗi đẩy chat không được làm hỏng luồng giao dịch chính.
        }
    }
}
