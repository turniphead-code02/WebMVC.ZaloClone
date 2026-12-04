// Zalo Clone - Modern 4-Column Chat Engine (SignalR + Fetch API)
document.addEventListener("DOMContentLoaded", function () {
    const chatStream = document.getElementById("chatStream");
    const inputMessage = document.getElementById("inputMessage");
    const btnSend = document.getElementById("btnSend");
    const btnAttach = document.getElementById("btnAttach");
    const fileAttachmentInput = document.getElementById("fileAttachmentInput");
    const currentUserId = document.body.dataset.userId;
    let activeConvId = document.body.dataset.activeConvId;

    // Trạng thái Trả lời & Ghim tin nhắn
    let replyingTo = null; // { id, senderName, content }
    let currentPinnedMessageId = null;
    let hasMoreMessages = false;
    let isLoadingOlderMessages = false;

    // Tự động cuộn xuống tin nhắn cuối cùng khi mở trang
    if (chatStream) {
        chatStream.scrollTop = chatStream.scrollHeight;
    }

    function buildProfileUrl(userId) {
        if (!userId || userId === "00000000-0000-0000-0000-000000000000") return "";
        return `/Profile?id=${encodeURIComponent(userId)}`;
    }

    const initialHeaderAvatar = document.getElementById("chatHeaderAvatar");
    if (initialHeaderAvatar) {
        initialHeaderAvatar.addEventListener("click", () => {
            const url = initialHeaderAvatar.dataset.profileUrl;
            if (url) window.location.href = url;
        });
    }

    // 0. KHỞI TẠO GIAO DIỆN EMOJI, THANH GHIM & KHUNG TRẢ LỜI
    initEmojiPicker();
    const pinnedBanner = initPinnedBanner();
    const replyPreviewBar = initReplyPreviewBar();

    function initEmojiPicker() {
        const inputBar = document.querySelector(".chat-input-bar");
        if (!inputBar || !inputMessage) return;

        inputBar.style.position = "relative";

        const btnEmoji = document.createElement("button");
        btnEmoji.type = "button";
        btnEmoji.className = "btn-attach";
        btnEmoji.title = "Chèn biểu tượng cảm xúc";
        btnEmoji.innerHTML = `<i class="bi bi-emoji-smile"></i>`;

        const emojiPopup = document.createElement("div");
        emojiPopup.className = "shadow rounded-3 bg-white border p-2 d-none";
        emojiPopup.style.cssText = "position: absolute; bottom: 64px; left: 16px; z-index: 1050; width: 260px; display: grid; grid-template-columns: repeat(7, 1fr); gap: 4px;";

        const emojis = [
            "😀", "😂", "🤣", "😊", "🥰", "😍", "😘",
            "😎", "🤔", "😢", "😭", "😡", "😱", "😴",
            "👍", "👎", "👏", "🙏", "❤️", "💔", "🔥",
            "🎉", "✨", "💯", "🌹", "☕", "🍻", "👋"
        ];

        emojis.forEach(em => {
            const span = document.createElement("button");
            span.type = "button";
            span.className = "btn btn-sm btn-light p-1 fs-5 border-0";
            span.textContent = em;
            span.addEventListener("click", function () {
                inputMessage.value += em;
                inputMessage.focus();
            });
            emojiPopup.appendChild(span);
        });

        btnEmoji.addEventListener("click", function (e) {
            e.stopPropagation();
            emojiPopup.classList.toggle("d-none");
        });

        document.addEventListener("click", function (e) {
            if (!emojiPopup.contains(e.target) && e.target !== btnEmoji) {
                emojiPopup.classList.add("d-none");
            }
        });

        inputBar.insertBefore(btnEmoji, inputMessage);
        inputBar.appendChild(emojiPopup);
    }

    function initPinnedBanner() {
        const chatHeader = document.querySelector(".main-chat-panel .chat-header");
        if (!chatHeader) return null;

        const banner = document.createElement("div");
        banner.id = "pinnedMessageBanner";
        banner.className = "d-none align-items-center justify-content-between px-3 py-2 bg-light border-bottom";
        banner.style.cssText = "font-size: 13px; cursor: pointer;";
        banner.innerHTML = `
            <div class="d-flex align-items-center gap-2 text-truncate me-2" id="pinnedBannerJump" title="Bấm để đi tới tin nhắn đã ghim">
                <i class="bi bi-pin-angle-fill text-primary fs-6"></i>
                <div class="text-truncate">
                    <span class="fw-semibold text-primary me-1" id="pinnedBannerSender"></span>
                    <span class="text-muted" id="pinnedBannerContent"></span>
                </div>
            </div>
            <button type="button" class="btn btn-sm btn-outline-secondary py-0 px-2" id="btnUnpinBanner" title="Bỏ ghim tin nhắn">
                Bỏ ghim
            </button>
        `;

        chatHeader.insertAdjacentElement("afterend", banner);

        banner.querySelector("#pinnedBannerJump").addEventListener("click", () => {
            if (currentPinnedMessageId) {
                scrollToMessage(currentPinnedMessageId);
            }
        });

        banner.querySelector("#btnUnpinBanner").addEventListener("click", (e) => {
            e.stopPropagation();
            if (currentPinnedMessageId) {
                togglePinMessage(currentPinnedMessageId);
            }
        });

        return banner;
    }

    function updatePinnedBanner(pinData) {
        if (!pinnedBanner) return;

        if (!pinData || !pinData.messageId) {
            currentPinnedMessageId = null;
            pinnedBanner.classList.add("d-none");
            pinnedBanner.classList.remove("d-flex");
            return;
        }

        currentPinnedMessageId = pinData.messageId;
        pinnedBanner.querySelector("#pinnedBannerSender").textContent = `${pinData.senderName || "Tin nhắn"}:`;
        pinnedBanner.querySelector("#pinnedBannerContent").textContent = pinData.content || "";
        pinnedBanner.classList.remove("d-none");
        pinnedBanner.classList.add("d-flex");
    }

    function initReplyPreviewBar() {
        const inputBar = document.querySelector(".main-chat-panel .chat-input-bar");
        if (!inputBar) return null;

        const bar = document.createElement("div");
        bar.id = "replyPreviewBar";
        bar.className = "d-none align-items-center justify-content-between px-3 py-2 bg-light border-top";
        bar.style.cssText = "font-size: 13px;";
        bar.innerHTML = `
            <div class="d-flex align-items-center gap-2 text-truncate me-2" style="border-left: 3px solid #0d6efd; padding-left: 8px;">
                <div class="text-truncate">
                    <div class="fw-semibold text-primary" id="replyPreviewSender" style="font-size: 12px;"></div>
                    <div class="text-muted text-truncate" id="replyPreviewContent" style="max-width: 480px;"></div>
                </div>
            </div>
            <button type="button" class="btn-close btn-sm" id="btnCancelReply" aria-label="Hủy trả lời"></button>
        `;

        inputBar.insertAdjacentElement("beforebegin", bar);

        bar.querySelector("#btnCancelReply").addEventListener("click", clearReplyState);
        return bar;
    }

    function setReplyState(msg) {
        replyingTo = {
            id: msg.id,
            senderName: msg.senderName,
            content: msg.content
        };
        if (replyPreviewBar) {
            replyPreviewBar.querySelector("#replyPreviewSender").textContent = `Đang trả lời ${msg.senderName}`;
            replyPreviewBar.querySelector("#replyPreviewContent").textContent = msg.content;
            replyPreviewBar.classList.remove("d-none");
            replyPreviewBar.classList.add("d-flex");
        }
        if (inputMessage) inputMessage.focus();
    }

    function clearReplyState() {
        replyingTo = null;
        if (replyPreviewBar) {
            replyPreviewBar.classList.add("d-none");
            replyPreviewBar.classList.remove("d-flex");
        }
    }

    async function scrollToMessage(messageId) {
        let target = document.querySelector(`.msg-row[data-message-id="${messageId}"]`);

        // Tin (ví dụ tin đang ghim) có thể chưa được tải: tải thêm trang cũ cho tới khi gặp (#32)
        for (let i = 0; !target && hasMoreMessages && i < 20; i++) {
            await loadOlderMessages();
            target = document.querySelector(`.msg-row[data-message-id="${messageId}"]`);
        }
        if (!target) return;

        target.scrollIntoView({ behavior: "smooth", block: "center" });
        const bubble = target.querySelector(".msg-bubble");
        if (bubble) {
            bubble.style.transition = "box-shadow 0.3s ease";
            bubble.style.boxShadow = "0 0 0 3px rgba(13, 110, 253, 0.55)";
            setTimeout(() => {
                bubble.style.boxShadow = "";
            }, 1500);
        }
    }

    // 1. KHỞI TẠO KẾT NỐI SIGNALR WEBSOCKET
    const connection = new signalR.HubConnectionBuilder()
        .withUrl("/chathub")
        .withAutomaticReconnect([0, 2000, 5000, 10000])
        .build();
    window.chetasChatConnection = connection;

    connection.on("ForceLogout", function (data) {
        alert((data && data.reason) || "Phiên đăng nhập của bạn đã hết hiệu lực.");
        window.location.replace("/Account/Logout");
    });

    // Nhận tin nhắn mới tức thời từ Server
    connection.on("ReceiveMessage", function (msg) {
        const isSystemMessage = msg.messageType === "System";
        if (msg.conversationId === activeConvId && chatStream) {
            if (msg.id && document.querySelector(`.msg-row[data-message-id="${msg.id}"]`)) {
                return;
            }
            const emptyHint = chatStream.querySelector(".text-center.text-muted");
            if (emptyHint) emptyHint.remove();

            const isSelf = !isSystemMessage && msg.senderId === currentUserId;
            const row = buildMessageRow({
                id: msg.id,
                senderId: msg.senderId || "",
                senderName: msg.senderName,
                senderAvatar: msg.senderAvatar,
                content: msg.content,
                messageType: msg.messageType,
                fileUrl: msg.fileUrl,
                fileName: msg.fileName,
                formattedTime: msg.createdAt || "Vừa xong",
                isSelf: isSelf,
                isRecalled: false,
                replyToId: msg.replyToId || null,
                replyToSenderName: msg.replyToSenderName || null,
                replyToContent: msg.replyToContent || null,
                isPinned: !!msg.isPinned,
                reactions: msg.reactions || []
            });

            chatStream.appendChild(row);
            chatStream.scrollTop = chatStream.scrollHeight;
            if (isSelf) {
                updateMessageStatus(msg.id, "Đã gửi");
                restoreMessageSeen(activeConvId);
            }

            if (typingIndicator) {
                typingIndicator.classList.add("d-none");
            }
            if (!isSelf && !document.hidden && connection.state === signalR.HubConnectionState.Connected && msg.id) {
                connection.invoke("MarkAsRead", activeConvId, msg.id).catch(() => {});
            }

            if (msg.fileUrl) {
                refreshAttachments(activeConvId);
            }
        } else if (!isSystemMessage && msg.senderId !== currentUserId) {
            // Tăng badge chưa đọc ở Cột 2 nếu đang mở hội thoại khác
            const convElement = document.querySelector(`.conv-item[data-id="${msg.conversationId}"]`);
            if (convElement) {
                const badge = convElement.querySelector(".unread-badge");
                if (badge) {
                    const nextCount = (parseInt(badge.dataset.unread || "0", 10) || 0) + 1;
                    badge.dataset.unread = String(nextCount);
                    badge.textContent = String(nextCount);
                    badge.classList.remove("d-none");
                }
            }
        }

        // Cập nhật preview tin nhắn ở Cột 2
        const convElement = document.querySelector(`.conv-item[data-id="${msg.conversationId}"]`);
        if (convElement) {
            const previewEl = convElement.querySelector(".conv-preview");
            const timeEl = convElement.querySelector(".conv-time");
            if (previewEl) {
                const prefix = (!isSystemMessage && msg.senderId === currentUserId) ? "Bạn: " : "";
                previewEl.textContent = prefix + msg.content;
            }
            if (timeEl) {
                timeEl.textContent = "Vừa xong";
            }
            const parent = convElement.parentElement;
            if (parent && parent.firstChild !== convElement) {
                parent.insertBefore(convElement, parent.firstChild);
            }
        }
    });
    connection.on("MessageSeen", function (data) {
        if (!data || data.conversationId !== activeConvId) return;
        if (data.userId === currentUserId) return;

        restoreMessageSeen(activeConvId);
    });
    // Nhận sự kiện Thu hồi tin nhắn real-time từ Server
    connection.on("MessageRecalled", function (data) {
        if (!data || !data.messageId) return;

        if (data.conversationId && data.isLastMessage) {
            const convElement = document.querySelector(`.conv-item[data-id="${data.conversationId}"]`);
            const previewEl = convElement ? convElement.querySelector(".conv-preview") : null;
            if (previewEl) {
                previewEl.textContent = "Tin nhắn đã được thu hồi";
            }
        }

        if (data.conversationId && data.conversationId !== activeConvId) return;

        const row = document.querySelector(`.msg-row[data-message-id="${data.messageId}"]`);
        if (row) {
            const bubble = row.querySelector(".msg-bubble");
            if (bubble) {
                bubble.innerHTML = `<em class="opacity-75">Tin nhắn đã được thu hồi</em>`;
            }
            row.querySelectorAll(".btn-recall-msg, .btn-reply-msg, .btn-pin-msg, .btn-react-msg, .reaction-picker-popover, .msg-reactions, .pin-badge").forEach(el => el.remove());
        }

        document.querySelectorAll(`.reply-quote-box[data-reply-target="${data.messageId}"] > div:last-child`).forEach(el => {
            el.textContent = "Tin nhắn đã được thu hồi";
        });

        if (currentPinnedMessageId === data.messageId) {
            updatePinnedBanner(null);
        }
        refreshAttachments(activeConvId);
    });

    connection.on("ReceiveError", function (errorMessage) {
        if (errorMessage) alert(errorMessage);
    });

    // Nhận sự kiện Thả cảm xúc (Reactions) real-time từ Server
    connection.on("MessageReactionUpdated", function (data) {
        if (!data || !data.messageId || (data.conversationId && data.conversationId !== activeConvId)) return;
        const row = document.querySelector(`.msg-row[data-message-id="${data.messageId}"]`);
        if (!row) return;
        const box = row.querySelector(".msg-reactions");
        if (!box) return;
        const normalized = (data.reactions || []).map(r => ({
            emoji: r.emoji,
            count: r.count,
            reactedByMe: Array.isArray(r.userIds) && r.userIds.includes(currentUserId),
            userNames: r.userNames || []
        }));
        box.innerHTML = renderReactionsHtml(normalized);
    });

    // Nhận sự kiện Ghim / Bỏ ghim tin nhắn real-time từ Server
    connection.on("MessagePinned", function (data) {
        if (data.conversationId !== activeConvId) return;

        document.querySelectorAll(".msg-row").forEach(row => {
            const pinBtn = row.querySelector(".btn-pin-msg");
            const badge = row.querySelector(".pin-badge");
            if (badge) badge.remove();
            if (pinBtn) pinBtn.textContent = "Ghim";
        });

        if (data.isPinned) {
            updatePinnedBanner({
                messageId: data.messageId,
                senderName: data.senderName,
                content: data.content
            });

            const targetRow = document.querySelector(`.msg-row[data-message-id="${data.messageId}"]`);
            if (targetRow) {
                const pinBtn = targetRow.querySelector(".btn-pin-msg");
                if (pinBtn) pinBtn.textContent = "Bỏ ghim";
                const timeRow = targetRow.querySelector(".msg-time");
                if (timeRow && !timeRow.querySelector(".pin-badge")) {
                    const badge = document.createElement("i");
                    badge.className = "bi bi-pin-angle-fill text-warning me-1 pin-badge";
                    badge.title = "Đang ghim";
                    timeRow.prepend(badge);
                }
            }
        } else {
            updatePinnedBanner(null);
        }
    });

    // Nhận trạng thái Online/Offline thật từ Server
    connection.on("PresenceChanged", function (data) {
        if (!data || !data.userId) return;
        document.querySelectorAll(`.conv-item[data-other-user-id="${data.userId}"] .online-indicator`).forEach(dot => {
            dot.classList.toggle("d-none", !data.isOnline);
        });
        const headerStatus = document.getElementById("chatHeaderStatus");
        if (headerStatus && headerStatus.dataset.otherUserId === data.userId) {
            headerStatus.classList.toggle("offline", !data.isOnline);
            const label = headerStatus.querySelector("span:last-child");
            if (label) label.textContent = data.isOnline ? "Trực tuyến" : "Ngoại tuyến";
        }
    });

    // Nhận trạng thái "Đang soạn tin..."
    const typingIndicator = document.getElementById("typingIndicator");
    let typingHideTimer = null;
    connection.on("UserTyping", function (data) {
        if (!data || data.conversationId !== activeConvId || data.userId === currentUserId || !typingIndicator) return;
        typingIndicator.textContent = `${data.senderName || "Ai đó"} đang soạn tin...`;
        typingIndicator.classList.remove("d-none");
        clearTimeout(typingHideTimer);
        typingHideTimer = setTimeout(() => {
            typingIndicator.classList.add("d-none");
        }, 2500);
    });

    connection.start()
        .then(() => console.log("SignalR ChatHub đã kết nối thành công!"))
        .catch(err => console.error("Lỗi kết nối SignalR:", err));

    // Đồng bộ lại danh sách tin nhắn (ID, ảnh/file, reply, pin, nút thu hồi) khi vừa tải trang (F5)
    if (activeConvId && chatStream) {
        syncCurrentConversationMessages(activeConvId);
    }

    async function syncCurrentConversationMessages(convId) {
        hasMoreMessages = false;
        isLoadingOlderMessages = false;
        try {
            const [msgRes, attRes] = await Promise.all([
                fetch(`/Chat/Messages?conversationId=${encodeURIComponent(convId)}&take=30`),
                fetch(`/Chat/Attachments?conversationId=${encodeURIComponent(convId)}`)
            ]);
            const msgData = await msgRes.json();
            const attData = await attRes.json();

            // Người dùng đã chuyển sang hội thoại khác trong lúc chờ: bỏ kết quả cũ (#15)
            if (convId !== activeConvId) return;

            if (msgData.success && msgData.data) {
                const pageMessages = Array.isArray(msgData.data) ? msgData.data : (msgData.data.messages || []);
                hasMoreMessages = Array.isArray(msgData.data) ? false : !!msgData.data.hasMore;
                renderMessagesList(pageMessages, msgData.data.pinnedMessage || null);
                await restoreMessageSeen(convId);
                fillViewportWithOlderMessages();
            }
            if (attData.success) {
                updateFilesList(attData.data || []);
            }
        } catch (err) {
            console.error("Lỗi đồng bộ tin nhắn:", err);
        }
    }

    async function loadOlderMessages() {
        if (!activeConvId || !chatStream || isLoadingOlderMessages || !hasMoreMessages) return;

        const firstRow = chatStream.querySelector(".msg-row[data-message-id]");
        const beforeId = firstRow ? firstRow.dataset.messageId : null;
        if (!beforeId) return;

        const convId = activeConvId;
        isLoadingOlderMessages = true;
        const prevScrollHeight = chatStream.scrollHeight;
        const prevScrollTop = chatStream.scrollTop;
        showOlderLoading(true);

        try {
            const res = await fetch(
                `/Chat/Messages?conversationId=${encodeURIComponent(convId)}&before=${encodeURIComponent(beforeId)}&take=30`
            );
            const data = await res.json();

            // Đã chuyển hội thoại trong lúc chờ: không chèn tin của hội thoại cũ vào hội thoại mới (#15)
            if (convId !== activeConvId) return;

            if (data.success && data.data) {
                const older = data.data.messages || [];
                hasMoreMessages = !!data.data.hasMore;
                if (older.length > 0) {
                    showOlderLoading(false);
                    prependOlderMessages(older);
                    chatStream.scrollTop = chatStream.scrollHeight - prevScrollHeight + prevScrollTop;
                }
            }
        } catch (err) {
            console.error("Lỗi tải tin nhắn cũ hơn:", err);
        } finally {
            isLoadingOlderMessages = false;
            showOlderLoading(false);
        }
    }

    // Dòng "Đang tải tin nhắn cũ…" ở đầu khung chat (#15)
    function showOlderLoading(visible) {
        if (!chatStream) return;
        let indicator = document.getElementById("olderMessagesLoading");
        if (!visible) {
            if (indicator) indicator.remove();
            return;
        }
        if (!indicator) {
            indicator = document.createElement("div");
            indicator.id = "olderMessagesLoading";
            indicator.className = "text-center text-muted small py-2";
            indicator.innerHTML = `<span class="spinner-border spinner-border-sm me-1" role="status"></span>Đang tải tin nhắn cũ…`;
        }
        chatStream.prepend(indicator);
    }

    // Trang đầu ngắn quá chưa có thanh cuộn thì không có sự kiện scroll: tự tải thêm cho tới khi đầy khung (#15)
    async function fillViewportWithOlderMessages() {
        const convId = activeConvId;
        for (let i = 0; i < 10; i++) {
            if (!chatStream || convId !== activeConvId || !hasMoreMessages) return;
            if (chatStream.scrollHeight > chatStream.clientHeight + 24) return;
            await loadOlderMessages();
        }
    }

    if (chatStream) {
        chatStream.addEventListener("scroll", function () {
            if (chatStream.scrollTop <= 24 && hasMoreMessages && !isLoadingOlderMessages) {
                loadOlderMessages();
            }
        });
    }

    function extractMessageAttachmentInfo(msg) {
        if (msg.isRecalled || (msg.messageType !== "Image" && msg.messageType !== "File")) {
            return { fileUrl: null, fileName: null };
        }

        const list = Array.isArray(msg.attachments) ? msg.attachments : [];
        const primary = list[0];
        if (primary) {
            return {
                fileUrl: primary.id ? `/Chat/File/${primary.id}` : getStorageUrl(primary.storageKey),
                fileName: primary.fileName || msg.content.replace(/^\[(Ảnh|Tệp)\]\s*/, "")
            };
        }

        return {
            fileUrl: null,
            fileName: msg.content ? msg.content.replace(/^\[(Ảnh|Tệp)\]\s*/, "") : null
        };
    }

    function prependOlderMessages(olderMessages) {
        if (!chatStream || !Array.isArray(olderMessages) || olderMessages.length === 0) return;

        const fragment = document.createDocumentFragment();
        olderMessages.forEach(msg => {
            if (msg.id && document.querySelector(`.msg-row[data-message-id="${msg.id}"]`)) return;
            const isRecalled = Boolean(msg.isRecalled) || msg.messageType === "Recalled";
            const attInfo = extractMessageAttachmentInfo(msg);

            fragment.appendChild(buildMessageRow({
                id: msg.id,
                senderId: msg.senderId || "",
                senderName: msg.senderName,
                senderAvatar: msg.senderAvatar,
                content: msg.content,
                messageType: msg.messageType,
                fileUrl: attInfo.fileUrl,
                fileName: attInfo.fileName,
                formattedTime: msg.formattedTime,
                isSelf: msg.isSelf,
                isRecalled: isRecalled,
                replyToId: msg.replyToId || null,
                replyToSenderName: msg.replyToSenderName || null,
                replyToContent: msg.replyToContent || null,
                isPinned: !!msg.isPinned && !isRecalled,
                reactions: msg.reactions || []
            }));
        });

        chatStream.prepend(fragment);
    }

    function renderMessagesList(messages, serverPinned = null) {
        if (!chatStream) return;
        chatStream.innerHTML = "";

        if (!messages || messages.length === 0) {
            updatePinnedBanner(serverPinned);
            chatStream.innerHTML = `<div class="text-center text-muted py-5">Chưa có tin nhắn nào. Hãy gửi lời chào nhé! 👋</div>`;
            return;
        }

        let pinnedMsg = null;

        messages.forEach(msg => {
            const isRecalled = Boolean(msg.isRecalled) || msg.messageType === "Recalled";
            const attInfo = extractMessageAttachmentInfo(msg);

            if (msg.isPinned && !isRecalled) {
                pinnedMsg = {
                    messageId: msg.id,
                    senderName: msg.senderName,
                    content: msg.content
                };
            }

            const row = buildMessageRow({
                id: msg.id,
                senderId: msg.senderId || "",
                senderName: msg.senderName,
                senderAvatar: msg.senderAvatar,
                content: msg.content,
                messageType: msg.messageType,
                fileUrl: attInfo.fileUrl,
                fileName: attInfo.fileName,
                formattedTime: msg.formattedTime,
                isSelf: msg.isSelf,
                isRecalled: isRecalled,
                replyToId: msg.replyToId || null,
                replyToSenderName: msg.replyToSenderName || null,
                replyToContent: msg.replyToContent || null,
                isPinned: !!msg.isPinned && !isRecalled,
                reactions: msg.reactions || []
            });

            chatStream.appendChild(row);
        });

        // Tin ghim có thể cũ hơn trang đang tải (#32): ưu tiên dữ liệu server trả về
        updatePinnedBanner(serverPinned || pinnedMsg);
        chatStream.scrollTop = chatStream.scrollHeight;
    }
    
    let seenRequestId = 0;

    async function restoreMessageSeen(convId) {
        const requestId = ++seenRequestId;

        try {
            const res = await fetch(
                `/Home/GetMessageSeenData?conversationId=${convId}`,
                { cache: "no-store" }
            );

            if (!res.ok) return;

            const data = await res.json();

            if (!data.success ||
                convId !== activeConvId ||
                requestId !== seenRequestId) return;

            if (!data.lastOwnMessageId) return;

            const rows = chatStream.querySelectorAll(".msg-row.outgoing");
            const lastOwn = rows[rows.length - 1];

            if (!lastOwn ||
                lastOwn.dataset.messageId !== data.lastOwnMessageId) return;

            const seenMembers = data.seenMembers || [];
            const seenCount = seenMembers.length;

            let status = "Đã gửi";

            if (seenCount > 0) {
                status = data.isGroup
                    ? `Đã xem (${seenCount})`
                    : "Đã xem";
            }

            updateMessageStatus(
                data.lastOwnMessageId,
                status,
                seenMembers
            );

        } catch (err) {
            console.error("Lỗi tải trạng thái đã xem:", err);
        }
    }
    function updateMessageStatus(messageId, status, seenMembers = []) {
    if (!chatStream) return;

    const row = chatStream.querySelector(
        `.msg-row.outgoing[data-message-id="${messageId}"]`
    );

    if (!row) return;

    chatStream.querySelectorAll(".message-seen-status")
        .forEach(el => el.remove());

    const statusEl = document.createElement("div");
    statusEl.className = "message-seen-status";

    statusEl.style.cssText =
        "font-size: 11px; color: #6b7280; text-align: right; margin-top: 3px;";

    statusEl.textContent = status;

    if (seenMembers.length > 0) {
        statusEl.style.cursor = "pointer";

        statusEl.addEventListener("click", function () {
            showSeenMembers(seenMembers);
        });
    }

    row.querySelector(".msg-bubble-wrap")?.appendChild(statusEl);
}
    function showSeenMembers(members) {
        let modal = document.getElementById("seenMembersModal");

        if (!modal) {
            modal = document.createElement("div");
            modal.id = "seenMembersModal";
            modal.className = "modal fade";
            modal.tabIndex = -1;

            modal.innerHTML = `
            <div class="modal-dialog modal-dialog-centered modal-dialog-scrollable">
                <div class="modal-content">
                    <div class="modal-header">
                        <h5 class="modal-title"></h5>
                        <button type="button" class="btn-close"
                            data-bs-dismiss="modal"></button>
                    </div>
                    <div class="modal-body"></div>
                </div>
            </div>`;

            document.body.appendChild(modal);
        }

        modal.querySelector(".modal-title").textContent =
            `Đã xem (${members.length})`;

        modal.querySelector(".modal-body").innerHTML =
            members.map(m => {
                const name = m.displayName || "Thành viên";

                const avatar = m.avatarUrl
                    ? `<img src="${escapeHtml(m.avatarUrl)}" class="avatar-img">`
                    : escapeHtml(name.charAt(0).toUpperCase());

                const time = m.lastReadAt
                    ? new Date(m.lastReadAt).toLocaleString("vi-VN")
                    : "";

                const profileUrl = buildProfileUrl(m.userId);
                const innerHtml = `
                    <div class="member-avatar flex-shrink-0">
                        ${avatar}
                    </div>
                    <div class="flex-grow-1">
                        <div class="fw-semibold">${escapeHtml(name)}</div>
                        <div class="text-muted small">
                            Đọc gần nhất: ${time}
                        </div>
                    </div>`;

                const wrappedMember = profileUrl
                    ? `<a href="${profileUrl}" class="d-flex align-items-center gap-3 flex-grow-1 text-decoration-none text-reset member-profile-link" title="Xem trang cá nhân ${escapeHtml(name)}">${innerHtml}</a>`
                    : `<div class="d-flex align-items-center gap-3 flex-grow-1">${innerHtml}</div>`;

                return `
                <div class="d-flex align-items-center gap-3 py-3 border-bottom">
                    ${wrappedMember}
                    <i class="bi bi-check-all text-success"></i>
                </div>`;
            }).join("");

        bootstrap.Modal.getOrCreateInstance(modal).show();
    }
    const REACTION_EMOJIS = ["👍", "❤️", "😂", "😮", "😢", "🔥"];

    function renderReactionsHtml(reactions) {
        if (!Array.isArray(reactions) || reactions.length === 0) return "";
        return reactions.map(r => {
            const names = Array.isArray(r.userNames) && r.userNames.length > 0
                ? r.userNames.join(", ")
                : "";
            return `<button type="button" class="reaction-pill ${r.reactedByMe ? "reacted" : ""}" data-emoji="${escapeHtml(r.emoji)}" title="${escapeHtml(names)}">
                        <span>${escapeHtml(r.emoji)}</span>
                        <span>${Number(r.count) || 0}</span>
                    </button>`;
        }).join("");
    }

    function buildMessageRow(msg) {
        if (msg.messageType === "System" && !msg.isRecalled) {
            const sysRow = document.createElement("div");
            sysRow.className = "msg-row justify-content-center align-self-center my-1";
            if (msg.id) sysRow.dataset.messageId = msg.id;
            const rawText = msg.content || "";
            const isCallLog = rawText.startsWith("📞") && msg.formattedTime;
            sysRow.innerHTML = isCallLog
                ? `<div class="px-3 py-1 rounded-pill bg-light border text-muted small d-inline-flex align-items-center gap-2"><span>${escapeHtml(rawText)}</span><span class="opacity-75" style="font-size: 0.72rem;">${escapeHtml(msg.formattedTime)}</span></div>`
                : `<div class="px-3 py-1 rounded-pill bg-light border text-muted small">${escapeHtml(rawText)}</div>`;
            return sysRow;
        }

        const rawInitials = msg.senderName ? msg.senderName.split(" ").map(n => n[0]).slice(-2).join("") : "U";
        const initials = escapeHtml(rawInitials);
        let bubbleContent = escapeHtml(msg.content);

        if (msg.isRecalled) {
            bubbleContent = `<em class="opacity-75">Tin nhắn đã được thu hồi</em>`;
        } else if (msg.messageType === "Image" && msg.fileUrl) {
            const inlineUrl = msg.fileUrl.includes("?") ? `${msg.fileUrl}&inline=true` : `${msg.fileUrl}?inline=true`;
            const safeName = escapeHtml(msg.fileName || "Ảnh");
            bubbleContent = `
                <img src="${escapeHtml(inlineUrl)}"
                     alt="${safeName}"
                     class="img-fluid rounded-3 mb-1 chat-image-thumb"
                     style="max-height: 220px;"
                     data-lightbox-src="${escapeHtml(inlineUrl)}"
                     data-lightbox-download="${escapeHtml(msg.fileUrl)}"
                     data-lightbox-name="${safeName}" />
                <div class="small opacity-75">${escapeHtml(msg.fileName || "")}</div>`;
        } else if (msg.messageType === "File" && msg.fileUrl) {
            bubbleContent = `
                <div class="d-flex align-items-center gap-2">
                    <i class="bi bi-file-earmark-arrow-down fs-4"></i>
                    <a href="${escapeHtml(msg.fileUrl)}" download class="text-decoration-none fw-semibold ${msg.isSelf ? "text-white" : "text-primary"}">
                        ${escapeHtml(msg.fileName || "Tệp đính kèm")}
                    </a>
                </div>`;
        }

        let replyQuoteHtml = "";
        if (msg.replyToId && !msg.isRecalled) {
            const borderColor = msg.isSelf ? "rgba(255,255,255,0.85)" : "#0d6efd";
            const bgColor = msg.isSelf ? "rgba(255,255,255,0.18)" : "rgba(13,110,253,0.08)";
            replyQuoteHtml = `
                <div class="reply-quote-box mb-1 px-2 py-1 rounded-2" data-reply-target="${msg.replyToId}" style="cursor: pointer; font-size: 12px; border-left: 3px solid ${borderColor}; background: ${bgColor};">
                    <div class="fw-semibold" style="font-size: 11px;">${escapeHtml(msg.replyToSenderName || "Tin nhắn")}</div>
                    <div class="text-truncate" style="max-width: 240px; opacity: 0.85;">${escapeHtml(msg.replyToContent || "")}</div>
                </div>`;
        }

        const pinBadgeHtml = (msg.isPinned && !msg.isRecalled)
            ? `<i class="bi bi-pin-angle-fill text-warning me-1 pin-badge" title="Đang ghim"></i>`
            : "";

        const reactBtnHtml = (!msg.isRecalled && msg.id)
            ? `<button type="button" class="btn btn-link btn-sm text-muted p-0 ms-2 text-decoration-none btn-react-msg" title="Thả cảm xúc" style="font-size: 12px;"><i class="bi bi-emoji-smile"></i></button>`
            : "";

        const replyBtnHtml = (!msg.isRecalled && msg.id)
            ? `<button type="button" class="btn btn-link btn-sm text-muted p-0 ms-2 text-decoration-none btn-reply-msg" title="Trả lời tin nhắn" style="font-size: 11px;">Trả lời</button>`
            : "";

        const pinBtnHtml = (!msg.isRecalled && msg.id)
            ? `<button type="button" class="btn btn-link btn-sm text-muted p-0 ms-2 text-decoration-none btn-pin-msg" title="Ghim tin nhắn" style="font-size: 11px;">${msg.isPinned ? "Bỏ ghim" : "Ghim"}</button>`
            : "";

        const recallHtml = (msg.isSelf && !msg.isRecalled && msg.id)
            ? `<button type="button" class="btn btn-link btn-sm text-muted p-0 ms-2 text-decoration-none btn-recall-msg" data-id="${msg.id}" title="Thu hồi tin nhắn" style="font-size: 11px;">Thu hồi</button>`
            : "";

        const reactionsHtml = !msg.isRecalled ? renderReactionsHtml(msg.reactions || []) : "";

        const row = document.createElement("div");
        row.className = `msg-row ${msg.isSelf ? "outgoing" : "incoming"}`;
        if (msg.id) row.dataset.messageId = msg.id;

        const profileUrl = buildProfileUrl(msg.senderId);
        const avatarHtml = msg.senderAvatar
            ? `<img src="${escapeHtml(msg.senderAvatar)}" alt="${escapeHtml(msg.senderName)}" class="avatar-img" />`
            : initials;
        const avatarBlock = profileUrl
            ? `<a href="${profileUrl}" class="msg-avatar profile-link-avatar" title="Xem trang cá nhân ${escapeHtml(msg.senderName)}">${avatarHtml}</a>`
            : `<div class="msg-avatar" title="${escapeHtml(msg.senderName)}">${avatarHtml}</div>`;
        const senderNameBlock = !msg.isSelf
            ? (profileUrl
                ? `<a href="${profileUrl}" class="msg-sender-name profile-link-name" title="Xem trang cá nhân ${escapeHtml(msg.senderName)}">${escapeHtml(msg.senderName)}</a>`
                : `<div class="msg-sender-name">${escapeHtml(msg.senderName)}</div>`)
            : "";

        row.innerHTML = `
            ${avatarBlock}
            <div class="msg-bubble-wrap" style="position: relative;">
                ${senderNameBlock}
                <div class="msg-bubble">${replyQuoteHtml}${bubbleContent}</div>
                <div class="msg-reactions ${msg.isSelf ? "justify-content-end" : ""}">${reactionsHtml}</div>
                <div class="msg-time d-flex align-items-center ${msg.isSelf ? "justify-content-end" : ""}">
                    ${pinBadgeHtml}
                    <span>${msg.formattedTime || "Vừa xong"}</span>
                    ${reactBtnHtml}
                    ${replyBtnHtml}
                    ${pinBtnHtml}
                    ${recallHtml}
                </div>
            </div>
        `;

        const quoteBox = row.querySelector(".reply-quote-box");
        if (quoteBox) {
            quoteBox.addEventListener("click", () => scrollToMessage(msg.replyToId));
        }

        const btnReply = row.querySelector(".btn-reply-msg");
        if (btnReply) {
            btnReply.addEventListener("click", () => setReplyState(msg));
        }

        const btnPin = row.querySelector(".btn-pin-msg");
        if (btnPin) {
            btnPin.addEventListener("click", () => togglePinMessage(msg.id));
        }

        const btnRecall = row.querySelector(".btn-recall-msg");
        if (btnRecall) {
            btnRecall.addEventListener("click", () => recallMessage(msg.id));
        }

        return row;
    }

    async function togglePinMessage(messageId) {
        if (!messageId) return;
        try {
            const res = await fetch("/Chat/TogglePinMessage", {
                method: "POST",
                headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                body: JSON.stringify({ messageId: messageId })
            });
            const data = await res.json();
            if (!data.success) {
                alert(data.message || "Không thể ghim/bỏ ghim tin nhắn.");
            }
        } catch (err) {
            console.error("Lỗi ghim tin nhắn:", err);
            alert("Lỗi kết nối khi ghim tin nhắn.");
        }
    }

    async function recallMessage(messageId) {
        if (!messageId) return;
        if (!confirm("Bạn có chắc chắn muốn thu hồi tin nhắn này?")) return;

        try {
            const res = await fetch("/Chat/RecallMessage", {
                method: "POST",
                headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                body: JSON.stringify({ messageId: messageId })
            });
            const data = await res.json();
            if (!data.success) {
                alert(data.message || "Không thể thu hồi tin nhắn.");
            }
        } catch (err) {
            console.error("Lỗi thu hồi tin nhắn:", err);
            alert("Lỗi kết nối khi thu hồi tin nhắn.");
        }
    }

    // 2. GỬI TIN NHẮN VĂN BẢN (Hỗ trợ kèm ReplyToId + gửi ảnh dán / file kéo-thả)
    let isSendingMessage = false;
    async function sendMessage() {
        if (isSendingMessage || !inputMessage) return;
        const content = inputMessage.value.trim();
        if (!content) {
            if (typeof pendingUploadFile !== "undefined" && pendingUploadFile) {
                await uploadPendingFile();
            }
            return;
        }
        if (!activeConvId) return;

        isSendingMessage = true;
        if (btnSend) btnSend.disabled = true;

        const replyId = replyingTo ? replyingTo.id : null;

        try {
            const res = await fetch("/Chat/SendMessage", {
                method: "POST",
                headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                body: JSON.stringify({
                    conversationId: activeConvId,
                    content: content,
                    replyToId: replyId
                })
            });
            const data = await res.json().catch(() => null);
            if (!res.ok || !data || !data.success) {
                alert((data && data.message) || "Không thể gửi tin nhắn!");
                return;
            }
            inputMessage.value = "";
            clearReplyState();
            inputMessage.focus();
        } catch (err) {
            console.error("Lỗi khi gửi tin nhắn:", err);
            alert("Không thể kết nối máy chủ khi gửi tin nhắn.");
        } finally {
            isSendingMessage = false;
            if (btnSend) btnSend.disabled = false;
        }
    }

    if (btnSend) {
        btnSend.addEventListener("click", function (e) {
            e.preventDefault();
            sendMessage();
        });
    }

    let lastTypingSentAt = 0;
    if (inputMessage) {
        inputMessage.addEventListener("keydown", function (e) {
            if (e.isComposing || e.keyCode === 229) return;
            if (e.key === "Enter" && !e.shiftKey) {
                e.preventDefault();
                e.stopPropagation();
                sendMessage();
            }
        });
        inputMessage.addEventListener("input", function () {
            const now = Date.now();
            if (activeConvId && connection.state === signalR.HubConnectionState.Connected && now - lastTypingSentAt > 1500) {
                lastTypingSentAt = now;
                connection.invoke("Typing", activeConvId).catch(() => {});
            }
        });
    }

    // 3. GỬI TỆP ĐÍNH KÈM / ẢNH, DÁN ẢNH CTRL+V, KÉO-THẢ & LIGHTBOX
    const allowedImageExts = [".jpg", ".jpeg", ".png", ".webp", ".gif"];
    const allowedDocExts = [".pdf", ".docx", ".xlsx", ".pptx", ".zip", ".txt"];
    const pendingFilePreviewBar = document.getElementById("pendingFilePreviewBar");
    const pendingFileThumb = document.getElementById("pendingFileThumb");
    const pendingFileIcon = document.getElementById("pendingFileIcon");
    const pendingFileName = document.getElementById("pendingFileName");
    const pendingFileMeta = document.getElementById("pendingFileMeta");
    const btnSendPendingFile = document.getElementById("btnSendPendingFile");
    const btnCancelPendingFile = document.getElementById("btnCancelPendingFile");
    const chatDropOverlay = document.getElementById("chatDropOverlay");
    const mainChatPanel = document.querySelector(".main-chat-panel");

    let pendingUploadFile = null;
    let pendingObjectUrl = null;
    let isUploadingPendingFile = false;

    function validateChatFile(file) {
        if (!file || !file.name) return { ok: false, message: "Tệp không hợp lệ." };
        const dotIdx = file.name.lastIndexOf(".");
        const ext = dotIdx >= 0 ? file.name.substring(dotIdx).toLowerCase() : "";
        const isImage = allowedImageExts.includes(ext);
        const isDoc = allowedDocExts.includes(ext);
        if (!isImage && !isDoc) {
            return {
                ok: false,
                message: "Định dạng không hỗ trợ! Chỉ chấp nhận ảnh (.jpg, .jpeg, .png, .gif, .webp) hoặc file (.pdf, .docx, .xlsx, .pptx, .zip, .txt)."
            };
        }
        const maxBytes = isImage ? 10 * 1024 * 1024 : 50 * 1024 * 1024;
        if (file.size > maxBytes) {
            return {
                ok: false,
                message: isImage ? "Ảnh vượt quá giới hạn 10 MB!" : "File đính kèm vượt quá giới hạn 50 MB!"
            };
        }
        return { ok: true, isImage };
    }

    function clearPendingFile() {
        pendingUploadFile = null;
        if (pendingObjectUrl) {
            URL.revokeObjectURL(pendingObjectUrl);
            pendingObjectUrl = null;
        }
        if (pendingFilePreviewBar) pendingFilePreviewBar.classList.add("d-none");
        if (pendingFileThumb) {
            pendingFileThumb.src = "";
            pendingFileThumb.classList.add("d-none");
        }
        if (pendingFileIcon) pendingFileIcon.classList.add("d-none");
    }

    function setPendingFile(file) {
        const check = validateChatFile(file);
        if (!check.ok) {
            alert(check.message);
            return false;
        }
        clearPendingFile();
        pendingUploadFile = file;
        if (pendingFileName) pendingFileName.textContent = file.name;
        if (pendingFileMeta) {
            const kb = Math.max(1, Math.round(file.size / 1024));
            pendingFileMeta.textContent = kb >= 1024 ? `${(kb / 1024).toFixed(1)} MB` : `${kb} KB`;
        }
        if (check.isImage && pendingFileThumb) {
            pendingObjectUrl = URL.createObjectURL(file);
            pendingFileThumb.src = pendingObjectUrl;
            pendingFileThumb.classList.remove("d-none");
        } else if (pendingFileIcon) {
            pendingFileIcon.classList.remove("d-none");
        }
        if (pendingFilePreviewBar) pendingFilePreviewBar.classList.remove("d-none");
        return true;
    }

    async function uploadChatFile(file) {
        if (!file || !activeConvId) return false;
        const check = validateChatFile(file);
        if (!check.ok) {
            alert(check.message);
            return false;
        }

        const formData = new FormData();
        formData.append("conversationId", activeConvId);
        formData.append("file", file);
        if (replyingTo && replyingTo.id) {
            formData.append("replyToId", replyingTo.id);
        }

        clearReplyState();

        try {
            const res = await fetch("/Chat/UploadFile", {
                method: "POST",
                headers: { "RequestVerificationToken": getAntiForgeryToken() },
                body: formData
            });
            const data = await res.json();
            if (!data.success) {
                alert(data.message || "Tải lên tệp không thành công!");
                return false;
            }
            return true;
        } catch (err) {
            console.error("Lỗi khi upload file:", err);
            alert("Lỗi khi tải file lên máy chủ.");
            return false;
        }
    }

    async function uploadPendingFile() {
        if (isUploadingPendingFile || !pendingUploadFile) return;
        const fileToUpload = pendingUploadFile;
        isUploadingPendingFile = true;
        if (btnSendPendingFile) btnSendPendingFile.disabled = true;
        try {
            const ok = await uploadChatFile(fileToUpload);
            if (ok) {
                clearPendingFile();
            }
        } finally {
            isUploadingPendingFile = false;
            if (btnSendPendingFile) btnSendPendingFile.disabled = false;
        }
    }

    if (btnSendPendingFile) {
        btnSendPendingFile.addEventListener("click", uploadPendingFile);
    }
    if (btnCancelPendingFile) {
        btnCancelPendingFile.addEventListener("click", clearPendingFile);
    }

    if (btnAttach && fileAttachmentInput) {
        fileAttachmentInput.setAttribute("accept", ".jpg,.jpeg,.png,.webp,.gif,.pdf,.docx,.xlsx,.pptx,.zip,.txt");
        btnAttach.addEventListener("click", () => fileAttachmentInput.click());

        fileAttachmentInput.addEventListener("change", async function () {
            if (!this.files || this.files.length === 0 || !activeConvId) return;
            const file = this.files[0];
            await uploadChatFile(file);
            fileAttachmentInput.value = "";
        });
    }

    // Dán ảnh chụp màn hình bằng Ctrl+V / Cmd+V
    document.addEventListener("paste", function (e) {
        if (!activeConvId || !e.clipboardData || !e.clipboardData.items) return;
        const target = e.target;
        const isOtherInput = target && (target.tagName === "INPUT" || target.tagName === "TEXTAREA") && target !== inputMessage;
        if (isOtherInput) return;

        for (const item of e.clipboardData.items) {
            if (item.kind === "file" && item.type.startsWith("image/")) {
                const rawFile = item.getAsFile();
                if (!rawFile) continue;
                e.preventDefault();
                const ext = item.type === "image/jpeg" ? ".jpg" : item.type === "image/webp" ? ".webp" : item.type === "image/gif" ? ".gif" : ".png";
                const now = new Date();
                const stamp = `${now.getFullYear()}${String(now.getMonth() + 1).padStart(2, "0")}${String(now.getDate()).padStart(2, "0")}-${String(now.getHours()).padStart(2, "0")}${String(now.getMinutes()).padStart(2, "0")}${String(now.getSeconds()).padStart(2, "0")}`;
                const namedFile = new File([rawFile], `anh-dan-${stamp}${ext}`, { type: item.type });
                setPendingFile(namedFile);
                if (inputMessage) inputMessage.focus();
                break;
            }
        }
    });

    // Kéo-thả ảnh / tệp trực tiếp vào khung chat
    if (mainChatPanel && chatDropOverlay) {
        let dragCounter = 0;
        mainChatPanel.addEventListener("dragenter", function (e) {
            if (!activeConvId || !e.dataTransfer || !Array.from(e.dataTransfer.types || []).includes("Files")) return;
            e.preventDefault();
            dragCounter++;
            chatDropOverlay.classList.remove("d-none");
        });
        mainChatPanel.addEventListener("dragover", function (e) {
            if (!activeConvId || !e.dataTransfer || !Array.from(e.dataTransfer.types || []).includes("Files")) return;
            e.preventDefault();
        });
        mainChatPanel.addEventListener("dragleave", function () {
            if (dragCounter > 0) dragCounter--;
            if (dragCounter === 0) {
                chatDropOverlay.classList.add("d-none");
            }
        });
        mainChatPanel.addEventListener("drop", function (e) {
            dragCounter = 0;
            chatDropOverlay.classList.add("d-none");
            if (!activeConvId || !e.dataTransfer || !e.dataTransfer.files || e.dataTransfer.files.length === 0) return;
            e.preventDefault();
            setPendingFile(e.dataTransfer.files[0]);
        });
    }

    // Lightbox xem ảnh ngay trong khung chat
    if (chatStream) {
        chatStream.addEventListener("click", function (e) {
            const img = e.target.closest(".chat-image-thumb");
            if (img) {
                const modalEl = document.getElementById("chatImageLightboxModal");
                const imgEl = document.getElementById("lightboxImageEl");
                const titleEl = document.getElementById("lightboxImageTitle");
                const dlEl = document.getElementById("lightboxDownloadBtn");
                if (modalEl && imgEl) {
                    imgEl.src = img.dataset.lightboxSrc || img.src;
                    if (titleEl) titleEl.textContent = img.dataset.lightboxName || "Xem ảnh";
                    if (dlEl) dlEl.href = img.dataset.lightboxDownload || img.src;
                    bootstrap.Modal.getOrCreateInstance(modalEl).show();
                }
                return;
            }

            const reactBtn = e.target.closest(".btn-react-msg");
            if (reactBtn) {
                e.stopPropagation();
                const row = reactBtn.closest(".msg-row[data-message-id]");
                if (row) toggleReactionPicker(row);
                return;
            }

            const pickBtn = e.target.closest(".reaction-pick-btn");
            if (pickBtn) {
                e.stopPropagation();
                const row = pickBtn.closest(".msg-row[data-message-id]");
                const emoji = pickBtn.dataset.emoji;
                closeAllReactionPickers();
                if (row && emoji) toggleMessageReaction(row.dataset.messageId, emoji);
                return;
            }

            const pill = e.target.closest(".reaction-pill");
            if (pill) {
                const row = pill.closest(".msg-row[data-message-id]");
                const emoji = pill.dataset.emoji;
                if (row && emoji) toggleMessageReaction(row.dataset.messageId, emoji);
            }
        });
    }

    document.addEventListener("click", function (e) {
        if (!e.target.closest(".reaction-picker-popover") && !e.target.closest(".btn-react-msg")) {
            closeAllReactionPickers();
        }
    });

    function closeAllReactionPickers() {
        document.querySelectorAll(".reaction-picker-popover").forEach(el => el.remove());
    }

    function toggleReactionPicker(row) {
        const wrap = row.querySelector(".msg-bubble-wrap");
        if (!wrap) return;
        const existing = wrap.querySelector(".reaction-picker-popover");
        closeAllReactionPickers();
        if (existing) return;

        const popover = document.createElement("div");
        popover.className = "reaction-picker-popover";
        popover.innerHTML = REACTION_EMOJIS.map(em =>
            `<button type="button" class="reaction-pick-btn" data-emoji="${em}" title="${em}">${em}</button>`
        ).join("");
        wrap.appendChild(popover);
    }

    async function toggleMessageReaction(messageId, emoji) {
        if (!messageId || !emoji) return;
        try {
            const res = await fetch("/Chat/ToggleReaction", {
                method: "POST",
                headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                body: JSON.stringify({ messageId, emoji })
            });
            const data = await res.json().catch(() => null);
            if (!res.ok || !data || !data.success) {
                if (data && data.message) alert(data.message);
                return;
            }
            const row = document.querySelector(`.msg-row[data-message-id="${messageId}"]`);
            const box = row ? row.querySelector(".msg-reactions") : null;
            if (box) {
                box.innerHTML = renderReactionsHtml(data.data || []);
            }
        } catch (err) {
            console.error("Lỗi thả cảm xúc:", err);
        }
    }

    // Tìm kiếm tin nhắn bên trong hội thoại
    const btnOpenConvSearch = document.getElementById("btnOpenConvSearch");
    const convSearchPanel = document.getElementById("convSearchPanel");
    const convSearchInput = document.getElementById("convSearchInput");
    const convSearchCount = document.getElementById("convSearchCount");
    const convSearchResults = document.getElementById("convSearchResults");
    const btnCloseConvSearch = document.getElementById("btnCloseConvSearch");
    let convSearchTimer = null;

    function closeConvSearch() {
        if (convSearchPanel) convSearchPanel.classList.add("d-none");
        if (convSearchInput) convSearchInput.value = "";
        if (convSearchCount) convSearchCount.textContent = "";
        if (convSearchResults) {
            convSearchResults.innerHTML = "";
            convSearchResults.classList.add("d-none");
        }
    }

    if (btnOpenConvSearch && convSearchPanel) {
        btnOpenConvSearch.addEventListener("click", function () {
            const willOpen = convSearchPanel.classList.contains("d-none");
            if (willOpen) {
                convSearchPanel.classList.remove("d-none");
                if (convSearchInput) convSearchInput.focus();
            } else {
                closeConvSearch();
            }
        });
    }

    if (btnCloseConvSearch) {
        btnCloseConvSearch.addEventListener("click", closeConvSearch);
    }

    if (convSearchInput) {
        convSearchInput.addEventListener("keydown", function (e) {
            if (e.key === "Escape") closeConvSearch();
        });
        convSearchInput.addEventListener("input", function () {
            clearTimeout(convSearchTimer);
            const q = this.value.trim();
            if (!q) {
                if (convSearchCount) convSearchCount.textContent = "";
                if (convSearchResults) {
                    convSearchResults.innerHTML = "";
                    convSearchResults.classList.add("d-none");
                }
                return;
            }
            convSearchTimer = setTimeout(async () => {
                if (!activeConvId) return;
                const searchingConvId = activeConvId;
                try {
                    const res = await fetch(`/Chat/SearchMessages?conversationId=${encodeURIComponent(searchingConvId)}&q=${encodeURIComponent(q)}`);
                    const json = await res.json();
                    if (searchingConvId !== activeConvId) return;
                    if (!json.success) return;

                    const hits = json.data || [];
                    if (convSearchCount) convSearchCount.textContent = `${hits.length} kết quả`;
                    if (!convSearchResults) return;
                    convSearchResults.classList.remove("d-none");

                    if (hits.length === 0) {
                        convSearchResults.innerHTML = `<div class="text-center text-muted small py-3">Không tìm thấy tin nhắn khớp với "${escapeHtml(q)}".</div>`;
                        return;
                    }

                    convSearchResults.innerHTML = hits.map(h => `
                        <div class="conv-search-hit" data-hit-id="${escapeHtml(h.messageId)}">
                            <div class="min-width-0">
                                <div class="fw-semibold small text-primary">${escapeHtml(h.senderName)}</div>
                                <div class="small text-dark text-truncate" style="max-width: 440px;">${escapeHtml(h.content)}</div>
                            </div>
                            <span class="text-muted text-nowrap" style="font-size: 11px;">${escapeHtml(h.formattedTime)}</span>
                        </div>
                    `).join("");
                } catch (err) {
                    console.error("Lỗi tìm kiếm tin nhắn:", err);
                }
            }, 250);
        });
    }

    if (convSearchResults) {
        convSearchResults.addEventListener("click", async function (e) {
            const hit = e.target.closest(".conv-search-hit");
            if (!hit) return;
            const msgId = hit.dataset.hitId;
            if (msgId) {
                await scrollToMessage(msgId);
            }
        });
    }

    // 4. CHUYỂN ĐỔI HỘI THOẠI MƯỢT MÀ KHI CLICK Ở CỘT 2 (Event Delegation để hỗ trợ nhóm mới tạo)
    const convScrollContainer = document.querySelector(".conv-scroll-container");
    if (convScrollContainer) {
        convScrollContainer.addEventListener("click", async function (e) {
            const item = e.target.closest(".conv-item");
            if (!item) return;
            e.preventDefault();
            const targetId = item.dataset.id;
            if (!targetId || targetId === activeConvId) return;

            document.querySelectorAll(".conv-item").forEach(el => el.classList.remove("active"));
            item.classList.add("active");
            const unreadBadge = item.querySelector(".unread-badge");
            if (unreadBadge) {
                unreadBadge.dataset.unread = "0";
                unreadBadge.textContent = "0";
                unreadBadge.classList.add("d-none");
            }
            if (typingIndicator) typingIndicator.classList.add("d-none");
            activeConvId = targetId;
            document.body.dataset.activeConvId = targetId;

            clearReplyState();
            updatePinnedBanner(null);
            history.pushState(null, "", `/?conversationId=${targetId}`);

            try {
                const res = await fetch(`/Home/GetConversationData?conversationId=${targetId}`);
                const data = await res.json();
                if (data.success) {
                    renderConversation(data, item);
                }
            } catch (err) {
                console.error("Lỗi khi tải cuộc trò chuyện:", err);
            }
        });
    }

    const directoryPanel = document.getElementById("directoryPanel");
    const btnToggleDirectory = document.getElementById("btnToggleDirectory");
    const btnCloseDirectory = document.getElementById("btnCloseDirectory");
    if (btnToggleDirectory && directoryPanel) {
        btnToggleDirectory.addEventListener("click", function () {
            if (window.innerWidth <= 1100) {
                directoryPanel.classList.toggle("show-drawer");
            } else {
                directoryPanel.classList.toggle("d-none");
            }
        });
    }
    if (btnCloseDirectory && directoryPanel) {
        btnCloseDirectory.addEventListener("click", function () {
            directoryPanel.classList.remove("show-drawer");
        });
    }

    function renderConversation(data, convItem) {
        const convName = convItem.querySelector(".conv-name")?.textContent || "";
        const resolvedHeaderName = data.partnerAlias || convName;
        const chatHeaderName = document.getElementById("chatHeaderName");
        if (chatHeaderName) chatHeaderName.textContent = resolvedHeaderName;

        const isDirect = !data.isGroup && !!data.otherUserId;
        const headerProfileUrl = isDirect ? buildProfileUrl(data.otherUserId) : "";
        const chatHeaderAvatar = document.getElementById("chatHeaderAvatar");
        const convAvatarEl = convItem.querySelector(".conv-avatar");
        if (chatHeaderAvatar) {
            if (convAvatarEl) {
                chatHeaderAvatar.innerHTML = convAvatarEl.innerHTML;
            }
            chatHeaderAvatar.dataset.profileUrl = headerProfileUrl;
            chatHeaderAvatar.classList.toggle("profile-avatar-clickable", !!headerProfileUrl);
            chatHeaderAvatar.title = headerProfileUrl ? `Xem trang cá nhân ${resolvedHeaderName}` : resolvedHeaderName;
        }

        const chatHeaderStatus = document.getElementById("chatHeaderStatus");
        if (chatHeaderStatus) {
            chatHeaderStatus.dataset.otherUserId = data.otherUserId || "";
            chatHeaderStatus.classList.toggle("offline", !data.isOnline);
            const label = chatHeaderStatus.querySelector("span:last-child");
            if (label) label.textContent = data.isOnline ? "Trực tuyến" : "Ngoại tuyến";
        }

        const btnCallEl = document.getElementById("btnStartCall");
        if (btnCallEl) btnCallEl.classList.toggle("d-none", !!data.isGroup);

        const btnEditNickname = document.getElementById("btnEditNickname");
        if (btnEditNickname) btnEditNickname.classList.toggle("d-none", !isDirect);

        const nicknameTargetUserId = document.getElementById("nicknameTargetUserId");
        const nicknameReturnConvId = document.getElementById("nicknameReturnConvId");
        const nicknamePartnerName = document.getElementById("nicknamePartnerName");
        const nicknameInput = document.getElementById("nicknameInput");
        const nicknamePartnerAvatar = document.getElementById("nicknamePartnerAvatar");
        if (isDirect) {
            const partnerName = data.partnerDisplayName || convName;
            if (nicknameTargetUserId) nicknameTargetUserId.value = data.otherUserId;
            if (nicknameReturnConvId) nicknameReturnConvId.value = activeConvId;
            if (nicknamePartnerName) nicknamePartnerName.textContent = partnerName;
            if (nicknameInput) nicknameInput.value = data.partnerAlias || partnerName;
            if (nicknamePartnerAvatar) {
                nicknamePartnerAvatar.innerHTML = data.partnerAvatarUrl
                    ? `<img src="${escapeHtml(data.partnerAvatarUrl)}" alt="${escapeHtml(partnerName)}" style="width:100%;height:100%;object-fit:cover;" />`
                    : escapeHtml(partnerName ? partnerName.charAt(0).toUpperCase() : "C");
            }
        }

        // Gọi API /Chat/Messages để lấy đầy đủ trạng thái Reply, Pin, Recall, Ảnh/File
        closeConvSearch();
        clearPendingFile();
        syncCurrentConversationMessages(activeConvId);

        const btnOpenAddMembers = document.getElementById("btnOpenAddMembers");
        const groupActionsBar = document.getElementById("groupActionsBar");
        if (btnOpenAddMembers) btnOpenAddMembers.classList.toggle("d-none", !(data.isGroup && data.isCurrentUserAdmin));
        if (groupActionsBar) groupActionsBar.classList.toggle("d-none", !data.isGroup);
        const btnDisbandGroupEl = document.getElementById("btnDisbandGroup");
        if (btnDisbandGroupEl) btnDisbandGroupEl.classList.toggle("d-none", !(data.isGroup && data.isCurrentUserAdmin));

        const memberList = document.getElementById("directoryMemberList");
        const memberCount = document.getElementById("directoryMemberCount");
        if (memberList && data.members) {
            if (memberCount) memberCount.textContent = data.members.length;
            memberList.innerHTML = data.members.map(m => {
                const rawInitials = m.displayName ? m.displayName.split(" ").map(n => n[0]).slice(-2).join("") : "U";
                const initials = escapeHtml(rawInitials);
                const avatarHtml = m.avatarUrl
                    ? `<img src="${escapeHtml(m.avatarUrl)}" alt="${escapeHtml(m.displayName)}" class="avatar-img" />`
                    : initials;
                const memberProfileUrl = buildProfileUrl(m.userId);
                const memberLinkInner = `
                        <div class="member-avatar flex-shrink-0">${avatarHtml}</div>
                        <div class="member-details text-truncate">
                            <h6 class="text-truncate">${escapeHtml(m.displayName)}</h6>
                            <p class="text-truncate">${escapeHtml(m.role === "Admin" ? "Trưởng nhóm" : (m.bio || "Thành viên"))}</p>
                        </div>`;
                const memberLinkBlock = memberProfileUrl
                    ? `<a href="${memberProfileUrl}" class="d-flex align-items-center gap-2 min-width-0 flex-grow-1 text-decoration-none member-profile-link" title="Xem trang cá nhân ${escapeHtml(m.displayName)}">${memberLinkInner}</a>`
                    : `<div class="d-flex align-items-center gap-2 min-width-0 flex-grow-1">${memberLinkInner}</div>`;
                const kickBtn = (data.isGroup && data.isCurrentUserAdmin && m.userId !== currentUserId)
                    ? `<button type="button" class="btn btn-link btn-sm text-danger p-0 btn-kick-member" data-user-id="${m.userId}" title="Xóa khỏi nhóm"><i class="bi bi-x-circle"></i></button>`
                    : "";
                return `
                    <div class="member-item justify-content-between">
                        ${memberLinkBlock}
                        ${kickBtn}
                    </div>
                `;
            }).join("");
        }

        updateFilesList(data.attachments || []);
    }

    async function refreshAttachments(convId) {
        try {
            const res = await fetch(`/Chat/Attachments?conversationId=${convId}`);
            const data = await res.json();
            if (data.success) {
                updateFilesList(data.data);
            }
        } catch (e) {
            console.error("Lỗi làm mới tệp:", e);
        }
    }

    function updateFilesList(attachments) {
        const fileList = document.getElementById("directoryFileList");
        const fileCount = document.getElementById("directoryFileCount");
        if (!fileList) return;

        if (fileCount) fileCount.textContent = attachments.length;
        if (attachments.length > 0) {
            fileList.innerHTML = attachments.map(f => `
                <div class="file-item">
                    <div class="file-left">
                        <div class="file-icon-box icon-box-${f.badgeColor}">
                            <i class="bi ${f.iconClass}"></i>
                        </div>
                        <div class="file-meta">
                            <h6 class="file-name" title="${escapeHtml(f.fileName)}">${escapeHtml(f.fileName)}</h6>
                            <p class="file-info">${f.formattedSize}</p>
                        </div>
                    </div>
                    <a href="${f.id ? `/Chat/File/${f.id}` : escapeHtml(getStorageUrl(f.storageKey))}" download class="btn-file-dl" title="Tải về">
                        <i class="bi bi-download"></i>
                    </a>
                </div>
            `).join("");
        } else {
            fileList.innerHTML = `<p class="text-muted small my-2">Chưa có tệp chia sẻ nào.</p>`;
        }
    }

    // 5. TÌM KIẾM HỘI THOẠI TRONG CỘT 2
    const searchConvInput = document.getElementById("searchConvInput");
    if (searchConvInput) {
        searchConvInput.addEventListener("input", function () {
            const query = this.value.toLowerCase().trim();
            document.querySelectorAll(".conv-item").forEach(item => {
                const name = item.querySelector(".conv-name")?.textContent.toLowerCase() || "";
                const preview = item.querySelector(".conv-preview")?.textContent.toLowerCase() || "";
                item.style.display = (name.includes(query) || preview.includes(query)) ? "flex" : "none";
            });
        });
    }

    // 6. MODAL TẠO NHÓM CHAT MỚI
    const createGroupModal = document.getElementById("createGroupModal");
    const friendsSelectionList = document.getElementById("friendsSelectionList");
    const btnSubmitCreateGroup = document.getElementById("btnSubmitCreateGroup");
    const newGroupTitle = document.getElementById("newGroupTitle");

    // Mục 11: tối thiểu 2 người khác (tổng 3 người tính cả bản thân)
    const MIN_GROUP_OTHER_MEMBERS = 2;
    const groupSelectedCount = document.getElementById("groupSelectedCount");
    const createGroupError = document.getElementById("createGroupError");

    function showCreateGroupError(message) {
        if (!createGroupError) {
            if (message) alert(message);
            return;
        }
        createGroupError.textContent = message || "";
        createGroupError.classList.toggle("d-none", !message);
    }

    function updateCreateGroupState() {
        const count = document.querySelectorAll(".group-friend-checkbox:checked").length;
        const enough = count >= MIN_GROUP_OTHER_MEMBERS;
        if (groupSelectedCount) {
            groupSelectedCount.textContent = `Đã chọn ${count}/${MIN_GROUP_OTHER_MEMBERS} người tối thiểu`;
            groupSelectedCount.classList.toggle("text-danger", !enough);
            groupSelectedCount.classList.toggle("text-success", enough);
        }
        if (btnSubmitCreateGroup && btnSubmitCreateGroup.dataset.loading !== "1") {
            btnSubmitCreateGroup.disabled = !enough;
        }
    }

    if (friendsSelectionList) {
        friendsSelectionList.addEventListener("change", function (e) {
            if (e.target.classList.contains("group-friend-checkbox")) {
                showCreateGroupError("");
                updateCreateGroupState();
            }
        });
    }

    if (createGroupModal && friendsSelectionList) {
        createGroupModal.addEventListener("show.bs.modal", async function () {
            showCreateGroupError("");
            updateCreateGroupState();
            friendsSelectionList.innerHTML = `<div class="text-center text-muted py-3 small">Đang tải danh sách bạn bè...</div>`;
            try {
                const res = await fetch("/Group/FriendsToInvite");
                const data = await res.json();
                if (data.success && data.data && data.data.length > 0) {
                    friendsSelectionList.innerHTML = data.data.map(f => `
                        <div class="form-check d-flex align-items-center gap-2 py-1 border-bottom">
                            <input class="form-check-input group-friend-checkbox" type="checkbox" value="${f.userId}" id="friend_${f.userId}">
                            <label class="form-check-label d-flex align-items-center gap-2 cursor-pointer flex-grow-1" for="friend_${f.userId}">
                                <strong>${escapeHtml(f.displayName)}</strong>
                                <span class="text-muted small">(${escapeHtml(f.email)})</span>
                            </label>
                        </div>
                    `).join("");
                } else {
                    friendsSelectionList.innerHTML = `<div class="text-center text-muted py-3 small">Chưa có bạn bè nào để tạo nhóm.<br /><a href="/Friend/Search" class="btn btn-sm btn-link">Tìm bạn bè ngay</a></div>`;
                }
            } catch (err) {
                friendsSelectionList.innerHTML = `<div class="text-danger small py-2">Không thể tải danh sách bạn bè.</div>`;
            }
            updateCreateGroupState();
        });
    }

    if (btnSubmitCreateGroup) {
        btnSubmitCreateGroup.addEventListener("click", async function () {
            const title = newGroupTitle?.value.trim();
            if (!title) {
                alert("Vui lòng nhập tên nhóm.");
                newGroupTitle?.focus();
                return;
            }

            const checkedFriendIds = Array.from(document.querySelectorAll(".group-friend-checkbox:checked"))
                .map(cb => cb.value);

            if (checkedFriendIds.length < MIN_GROUP_OTHER_MEMBERS) {
                showCreateGroupError(`Nhóm cần ít nhất 3 thành viên. Vui lòng chọn thêm ${MIN_GROUP_OTHER_MEMBERS - checkedFriendIds.length} người bạn.`);
                updateCreateGroupState();
                return;
            }

            const formData = new FormData();
            formData.append("Title", title);
            checkedFriendIds.forEach(id => formData.append("MemberIds", id));
            const newGroupAvatar = document.getElementById("newGroupAvatar");
            if (newGroupAvatar && newGroupAvatar.files && newGroupAvatar.files.length > 0) {
                formData.append("Avatar", newGroupAvatar.files[0]);
            }

            showCreateGroupError("");
            this.dataset.loading = "1";
            this.disabled = true;
            this.textContent = "Đang tạo...";

            const resetButton = () => {
                this.dataset.loading = "";
                this.textContent = "Tạo nhóm";
                updateCreateGroupState();
            };

            try {
                const res = await fetch("/Group/Create", {
                    method: "POST",
                    headers: { "RequestVerificationToken": getAntiForgeryToken() },
                    body: formData
                });
                const data = await res.json();
                if (data.success && data.data) {
                    window.location.href = `/?conversationId=${data.data.id}`;
                } else {
                    // Giữ nguyên modal, hiển thị lỗi từ server (ví dụ: chưa đủ 3 thành viên hợp lệ)
                    showCreateGroupError(data.message || "Tạo nhóm thất bại.");
                    resetButton();
                }
            } catch (err) {
                console.error("Lỗi tạo nhóm:", err);
                showCreateGroupError("Đã xảy ra lỗi khi tạo nhóm.");
                resetButton();
            }
        });
    }

    // 7. QUẢN LÝ NHÓM Ở CỘT 4 (Thêm thành viên, Xóa thành viên, Rời nhóm)
    const addGroupMembersModal = document.getElementById("addGroupMembersModal");
    const addMembersSelectionList = document.getElementById("addMembersSelectionList");
    const btnSubmitAddMembers = document.getElementById("btnSubmitAddMembers");
    const btnLeaveGroup = document.getElementById("btnLeaveGroup");
    const directoryMemberList = document.getElementById("directoryMemberList");

    if (addGroupMembersModal && addMembersSelectionList) {
        addGroupMembersModal.addEventListener("show.bs.modal", async function () {
            if (!activeConvId) return;
            addMembersSelectionList.innerHTML = `<div class="text-center text-muted py-3 small">Đang tải danh sách bạn bè...</div>`;
            try {
                const res = await fetch(`/Group/FriendsToInvite?groupId=${activeConvId}`);
                const data = await res.json();
                const available = (data.data || []).filter(f => !f.isAlreadyMember);
                if (data.success && available.length > 0) {
                    addMembersSelectionList.innerHTML = available.map(f => `
                        <div class="form-check d-flex align-items-center gap-2 py-1 border-bottom">
                            <input class="form-check-input add-member-checkbox" type="checkbox" value="${f.userId}" id="add_m_${f.userId}">
                            <label class="form-check-label d-flex align-items-center gap-2 cursor-pointer flex-grow-1" for="add_m_${f.userId}">
                                <strong>${escapeHtml(f.displayName)}</strong>
                                <span class="text-muted small">(${escapeHtml(f.email)})</span>
                            </label>
                        </div>
                    `).join("");
                } else {
                    addMembersSelectionList.innerHTML = `<div class="text-center text-muted py-3 small">Tất cả bạn bè của bạn đều đã ở trong nhóm này.</div>`;
                }
            } catch (err) {
                addMembersSelectionList.innerHTML = `<div class="text-danger small py-2">Không thể tải danh sách bạn bè.</div>`;
            }
        });
    }

    if (btnSubmitAddMembers) {
        btnSubmitAddMembers.addEventListener("click", async function () {
            const memberIds = Array.from(document.querySelectorAll(".add-member-checkbox:checked")).map(cb => cb.value);
            if (memberIds.length === 0) {
                alert("Vui lòng chọn ít nhất 1 người bạn.");
                return;
            }
            try {
                const res = await fetch("/Group/AddMembers", {
                    method: "POST",
                    headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                    body: JSON.stringify({ groupId: activeConvId, memberIds })
                });
                const data = await res.json();
                if (data.success) {
                    window.location.href = `/?conversationId=${activeConvId}`;
                } else {
                    alert(data.message || "Không thể thêm thành viên.");
                }
            } catch (err) {
                alert("Lỗi kết nối khi thêm thành viên.");
            }
        });
    }

    if (directoryMemberList) {
        directoryMemberList.addEventListener("click", async function (e) {
            const btn = e.target.closest(".btn-kick-member");
            if (!btn || !activeConvId) return;
            const memberId = btn.dataset.userId;
            if (!confirm("Bạn có chắc chắn muốn xóa thành viên này khỏi nhóm?")) return;

            try {
                const res = await fetch("/Group/RemoveMember", {
                    method: "POST",
                    headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                    body: JSON.stringify({ groupId: activeConvId, memberId })
                });
                const data = await res.json();
                if (data.success) {
                    window.location.href = `/?conversationId=${activeConvId}`;
                } else {
                    alert(data.message || "Không thể xóa thành viên.");
                }
            } catch (err) {
                alert("Lỗi kết nối khi xóa thành viên.");
            }
        });
    }

    if (btnLeaveGroup) {
        btnLeaveGroup.addEventListener("click", async function () {
            if (!activeConvId) return;

            let isCurrentAdmin = false;
            let otherMembers = [];

            try {
                const detailRes = await fetch(`/Group/Details?groupId=${activeConvId}`);
                const detailData = await detailRes.json();
                if (detailData.success && detailData.data && Array.isArray(detailData.data.members)) {
                    const sortedMembers = [...detailData.data.members].sort((a, b) =>
                        new Date(a.joinedAt || 0) - new Date(b.joinedAt || 0)
                    );
                    const me = sortedMembers.find(m => m.userId && m.userId.toLowerCase() === String(currentUserId).toLowerCase());
                    isCurrentAdmin = me?.role === "Admin";
                    otherMembers = sortedMembers.filter(m => m.userId && m.userId.toLowerCase() !== String(currentUserId).toLowerCase());
                }
            } catch (err) {
                console.error("Không lấy được chi tiết nhóm trước khi rời:", err);
            }

            let chosenNewAdminId = null;

            if (isCurrentAdmin) {
                if (otherMembers.length === 0) {
                    alert("Bạn là người cuối cùng trong nhóm. Vui lòng sử dụng chức năng Giải tán nhóm thay vì Rời nhóm.");
                    return;
                }

                // Cho phép chọn người nhận quyền trưởng nhóm (mặc định là người vào sớm nhất)
                const optionsText = otherMembers
                    .map((m, idx) => `${idx + 1}. ${m.displayName || m.userId}${idx === 0 ? " (vào sớm nhất)" : ""}`)
                    .join("\n");

                const inputChoice = prompt(
                    `Bạn đang là trưởng nhóm. Vui lòng chọn người nhận quyền trưởng nhóm trước khi rời:\n` +
                    `(Để trống hoặc nhấn OK để tự chuyển cho người vào sớm nhất)\n\n${optionsText}`,
                    "1"
                );

                if (inputChoice === null) {
                    return; // Người dùng bấm Cancel
                }

                const trimmed = inputChoice.trim();
                if (trimmed !== "") {
                    const index = parseInt(trimmed, 10) - 1;
                    if (isNaN(index) || index < 0 || index >= otherMembers.length) {
                        alert("Lựa chọn không hợp lệ.");
                        return;
                    }
                    chosenNewAdminId = otherMembers[index].userId;
                } else {
                    chosenNewAdminId = otherMembers[0].userId;
                }
            } else {
                if (!confirm("Bạn có chắc chắn muốn rời khỏi nhóm này?")) return;
            }

            try {
                const res = await fetch("/Group/Leave", {
                    method: "POST",
                    headers: { "Content-Type": "application/json", "RequestVerificationToken": getAntiForgeryToken() },
                    body: JSON.stringify({
                        groupId: activeConvId,
                        newAdminUserId: chosenNewAdminId
                    })
                });
                const data = await res.json();
                if (data.success) {
                    window.location.href = "/";
                } else {
                    alert(data.message || "Không thể rời nhóm.");
                }
            } catch (err) {
                alert("Lỗi kết nối khi rời nhóm.");
            }
        });
    }

    // 7b. GIẢI TÁN NHÓM (Mục 17 - chỉ trưởng nhóm)
    const btnDisbandGroup = document.getElementById("btnDisbandGroup");
    let disbandingConvId = null;

    function getAntiForgeryToken() {
        return document.querySelector('#groupAntiForgery input[name="__RequestVerificationToken"]')?.value
            || document.querySelector('input[name="__RequestVerificationToken"]')?.value
            || "";
    }

    function removeConversationFromList(convId) {
        const item = document.querySelector(`.conv-item[data-id="${convId}"]`);
        if (item) item.remove();
        const badgeCount = document.querySelector(".conv-header .badge-count");
        if (badgeCount) badgeCount.textContent = String(document.querySelectorAll(".conv-item").length);
    }

    if (btnDisbandGroup) {
        btnDisbandGroup.addEventListener("click", async function () {
            if (!activeConvId) return;
            const groupName = document.getElementById("chatHeaderName")?.textContent?.trim() || "này";
            if (!confirm(`Bạn có chắc chắn muốn GIẢI TÁN nhóm "${groupName}"?\n\nTất cả thành viên sẽ bị xóa khỏi nhóm, không ai có thể nhắn tin hay tải tệp của nhóm nữa. Hành động này không thể hoàn tác.`)) {
                return;
            }

            const convId = activeConvId;
            disbandingConvId = convId;
            this.disabled = true;

            try {
                const res = await fetch("/Group/Disband", {
                    method: "POST",
                    headers: {
                        "Content-Type": "application/json",
                        "RequestVerificationToken": getAntiForgeryToken()
                    },
                    body: JSON.stringify({ groupId: convId })
                });
                const data = await res.json().catch(() => ({}));
                if (res.ok && data.success) {
                    removeConversationFromList(convId);
                    window.location.href = "/";
                } else {
                    disbandingConvId = null;
                    this.disabled = false;
                    alert(data.message || "Không thể giải tán nhóm.");
                }
            } catch (err) {
                disbandingConvId = null;
                this.disabled = false;
                alert("Lỗi kết nối khi giải tán nhóm.");
            }
        });
    }

    // Nhóm bị giải tán: gỡ khỏi Cột 2; ai đang mở nhóm thì thông báo và đẩy ra ngoài
    connection.on("GroupDisbanded", function (data) {
        if (!data || !data.conversationId) return;
        const convId = data.conversationId;
        removeConversationFromList(convId);

        if (convId === disbandingConvId) return; // Chính mình vừa giải tán → đã tự chuyển trang

        if (convId === activeConvId) {
            alert("Nhóm đã bị giải tán.");
            window.location.href = "/";
        }
    });

    // Đổi trưởng nhóm (#31): đang mở nhóm thì tải lại Cột 4 để nút Thêm / Giải tán / Xóa hiện đúng quyền
    connection.on("GroupOwnerChanged", async function (data) {
        if (!data || data.conversationId !== activeConvId) return;
        const convItem = document.querySelector(`.conv-item[data-id="${data.conversationId}"]`);
        if (!convItem) return;
        try {
            const res = await fetch(`/Home/GetConversationData?conversationId=${encodeURIComponent(data.conversationId)}`);
            const convData = await res.json();
            if (convData.success && data.conversationId === activeConvId) {
                renderConversation(convData, convItem);
            }
        } catch (err) {
            console.error("Lỗi cập nhật quyền trưởng nhóm:", err);
        }
    });

    // Bị trưởng nhóm xóa khỏi nhóm (#29): bỏ nhóm khỏi Cột 2, đang mở thì báo và đưa ra ngoài
    connection.on("MemberRemoved", function (data) {
        if (!data || !data.conversationId) return;
        removeConversationFromList(data.conversationId);
        if (data.conversationId === activeConvId) {
            alert(`Bạn đã bị xóa khỏi nhóm "${data.title || ""}".`);
            window.location.href = "/";
        }
    });

    // Được thêm vào nhóm (tạo mới hoặc trưởng nhóm thêm vào): hiện nhóm ở Cột 2 ngay không cần F5
    connection.on("GroupCreated", function (data) {
        if (!data || !data.groupId) return;
        if (document.querySelector(`.conv-item[data-id="${data.groupId}"]`)) return;

        const container = document.querySelector(".conv-scroll-container");
        if (!container) return;

        const emptyHint = container.querySelector(".text-center.text-muted");
        if (emptyHint) emptyHint.remove();

        const title = data.title || "Nhóm chat";
        const avatarHtml = data.avatarUrl
            ? `<img src="${escapeHtml(data.avatarUrl)}" alt="${escapeHtml(title)}" class="avatar-img" />`
            : escapeHtml(title.substring(0, 1));

        const item = document.createElement("a");
        item.href = `?conversationId=${encodeURIComponent(data.groupId)}`;
        item.className = "conv-item";
        item.dataset.id = data.groupId;
        item.dataset.otherUserId = "";
        item.innerHTML = `
            <div class="conv-avatar-wrap">
                <div class="conv-avatar">${avatarHtml}</div>
                <span class="online-indicator d-none"></span>
            </div>
            <div class="conv-info">
                <div class="conv-info-top">
                    <span class="conv-name">${escapeHtml(title)}</span>
                    <span class="conv-time">Vừa xong</span>
                </div>
                <div class="d-flex align-items-center justify-content-between gap-2">
                    <div class="conv-preview mb-1">${escapeHtml(data.lastMessage || "Bạn đã được thêm vào nhóm")}</div>
                    <span class="unread-badge" data-unread="1">1</span>
                </div>
                <div class="conv-tags">
                    <span class="conv-tag tag-primary">Nhóm</span>
                </div>
            </div>
        `;
        container.insertBefore(item, container.firstChild);

        const badgeCount = document.querySelector(".conv-header .badge-count");
        if (badgeCount) badgeCount.textContent = String(document.querySelectorAll(".conv-item").length);
    });

    function getStorageUrl(storageKey) {
        if (!storageKey) return "#";
        const clean = storageKey.replace(/^\/+/, "");
        return clean.toLowerCase().startsWith("uploads/") ? `/${clean}` : `/uploads/${clean}`;
    }

    // 8. CUỘC GỌI THOẠI WEBRTC REAL-TIME QUA SIGNALR
    const btnStartCall = document.getElementById("btnStartCall");
    const callModalEl = document.getElementById("callModal");
    const callPeerName = document.getElementById("callPeerName");
    const callStatusText = document.getElementById("callStatusText");
    const callTimerEl = document.getElementById("callTimer");
    const callControlsIncoming = document.getElementById("callControlsIncoming");
    const callControlsActive = document.getElementById("callControlsActive");
    const btnAcceptCall = document.getElementById("btnAcceptCall");
    const btnRejectCall = document.getElementById("btnRejectCall");
    const btnEndCall = document.getElementById("btnEndCall");
    const btnToggleMute = document.getElementById("btnToggleMute");
    const remoteAudio = document.getElementById("remoteAudio");

    let callModal = callModalEl && window.bootstrap ? new bootstrap.Modal(callModalEl) : null;
    let peerConnection = null;
    let localStream = null;
    let callConvId = null;
    let incomingCallerId = null;
    let callTimerInterval = null;
    let callSeconds = 0;
    let isMuted = false;

    function startCallTimer() {
        stopCallTimer();
        callSeconds = 0;
        if (callTimerEl) {
            callTimerEl.textContent = "00:00";
            callTimerEl.classList.remove("d-none");
        }
        callTimerInterval = setInterval(() => {
            callSeconds++;
            const mins = String(Math.floor(callSeconds / 60)).padStart(2, "0");
            const secs = String(callSeconds % 60).padStart(2, "0");
            if (callTimerEl) callTimerEl.textContent = `${mins}:${secs}`;
        }, 1000);
    }

    function stopCallTimer() {
        if (callTimerInterval) {
            clearInterval(callTimerInterval);
            callTimerInterval = null;
        }
        if (callTimerEl) callTimerEl.classList.add("d-none");
    }

    async function createPeerConnection(targetConvId) {
        const pc = new RTCPeerConnection({
            iceServers: [{ urls: "stun:stun.l.google.com:19302" }]
        });

        pc.onicecandidate = (e) => {
            if (e.candidate) {
                connection.invoke("SendWebRtcSignal", targetConvId, JSON.stringify({ candidate: e.candidate })).catch(() => {});
            }
        };

        pc.ontrack = (e) => {
            if (remoteAudio && e.streams && e.streams[0]) {
                remoteAudio.srcObject = e.streams[0];
            }
        };

        try {
            localStream = await navigator.mediaDevices.getUserMedia({ audio: true, video: false });
            localStream.getTracks().forEach(track => pc.addTrack(track, localStream));
        } catch (err) {
            throw new Error("Không thể truy cập Microphone trên thiết bị này.");
        }

        return pc;
    }

    function cleanupCall() {
        stopCallTimer();
        if (peerConnection) {
            peerConnection.close();
            peerConnection = null;
        }
        if (localStream) {
            localStream.getTracks().forEach(t => t.stop());
            localStream = null;
        }
        if (remoteAudio) remoteAudio.srcObject = null;
        callConvId = null;
        incomingCallerId = null;
        isMuted = false;
        if (btnToggleMute) btnToggleMute.innerHTML = `<i class="bi bi-mic-fill"></i>`;
        if (callModal) callModal.hide();
    }

    function showCallUi(peerName, statusText, isIncoming) {
        if (callPeerName) callPeerName.textContent = peerName || "Cuộc gọi";
        if (callStatusText) callStatusText.textContent = statusText;
        if (callControlsIncoming) callControlsIncoming.style.setProperty("display", isIncoming ? "flex" : "none", "important");
        if (callControlsActive) callControlsActive.style.setProperty("display", isIncoming ? "none" : "flex", "important");
        if (callModal) callModal.show();
    }

    if (btnStartCall) {
        btnStartCall.addEventListener("click", async function () {
            if (!activeConvId || btnStartCall.classList.contains("d-none")) return;
            if (connection.state !== signalR.HubConnectionState.Connected) {
                alert("Chưa kết nối tới máy chủ SignalR.");
                return;
            }
            callConvId = activeConvId;
            const headerName = document.getElementById("chatHeaderName")?.textContent || "Cuộc gọi";
            showCallUi(headerName, "Đang đổ chuông...", false);
            try {
                peerConnection = await createPeerConnection(callConvId);
                await connection.invoke("CallUser", callConvId);
            } catch (err) {
                alert(err.message || "Không thể bắt đầu cuộc gọi.");
                cleanupCall();
            }
        });
    }

    connection.on("IncomingCall", function (data) {
        if (peerConnection || callConvId) return; // Đang bận hoặc đang đổ chuông
        callConvId = data.conversationId;
        incomingCallerId = data.callerId;
        showCallUi(data.callerName || "Cuộc gọi đến", "Cuộc gọi thoại đến...", true);
    });

    if (btnAcceptCall) {
        btnAcceptCall.addEventListener("click", async function () {
            if (!callConvId || !incomingCallerId) return;
            showCallUi(callPeerName?.textContent, "Đang kết nối âm thanh...", false);
            try {
                peerConnection = await createPeerConnection(callConvId);
                await connection.invoke("AcceptCall", callConvId, incomingCallerId);
            } catch (err) {
                alert(err.message || "Không thể nghe máy.");
                await connection.invoke("RejectCall", callConvId, incomingCallerId, "Thiết bị không có Microphone.").catch(() => {});
                cleanupCall();
            }
        });
    }

    if (btnRejectCall) {
        btnRejectCall.addEventListener("click", async function () {
            if (callConvId && incomingCallerId) {
                await connection.invoke("RejectCall", callConvId, incomingCallerId, "Người nhận từ chối cuộc gọi.").catch(() => {});
            }
            cleanupCall();
        });
    }

    if (btnEndCall) {
        btnEndCall.addEventListener("click", async function () {
            if (callConvId) {
                await connection.invoke("EndCall", callConvId).catch(() => {});
            }
            cleanupCall();
        });
    }

    if (btnToggleMute) {
        btnToggleMute.addEventListener("click", function () {
            if (!localStream) return;
            isMuted = !isMuted;
            localStream.getAudioTracks().forEach(t => { t.enabled = !isMuted; });
            this.innerHTML = isMuted ? `<i class="bi bi-mic-mute-fill text-danger"></i>` : `<i class="bi bi-mic-fill"></i>`;
        });
    }

    connection.on("CallAccepted", async function (data) {
        if (!peerConnection || data.conversationId !== callConvId) return;
        if (callStatusText) callStatusText.textContent = "Đang trò chuyện";
        startCallTimer();
        const offer = await peerConnection.createOffer();
        await peerConnection.setLocalDescription(offer);
        await connection.invoke("SendWebRtcSignal", callConvId, JSON.stringify({ sdp: offer }));
    });

    connection.on("CallRejected", function (data) {
        alert(data.reason || "Cuộc gọi bị từ chối.");
        cleanupCall();
    });

    connection.on("CallEnded", function (data) {
        if (!data || !callConvId || data.conversationId === callConvId) {
            cleanupCall();
        }
    });

    connection.on("ReceiveWebRtcSignal", async function (data) {
        if (!peerConnection || data.conversationId !== callConvId) return;
        const signal = JSON.parse(data.signalJson);
        if (signal.sdp) {
            await peerConnection.setRemoteDescription(new RTCSessionDescription(signal.sdp));
            if (signal.sdp.type === "offer") {
                const answer = await peerConnection.createAnswer();
                await peerConnection.setLocalDescription(answer);
                await connection.invoke("SendWebRtcSignal", callConvId, JSON.stringify({ sdp: answer }));
                if (callStatusText) callStatusText.textContent = "Đang trò chuyện";
                startCallTimer();
            }
        } else if (signal.candidate) {
            await peerConnection.addIceCandidate(new RTCIceCandidate(signal.candidate)).catch(() => {});
        }
    });

    function escapeHtml(str) {
        if (str === null || str === undefined) return "";
        return String(str)
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");
    }
});
