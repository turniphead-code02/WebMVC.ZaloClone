(function () {
    'use strict';

    const tokenInput = document.querySelector('input[name="__RequestVerificationToken"]');
    const messageBox = document.getElementById('friendActionMessage');

    function showMessage(message, isError) {
        if (!messageBox) return;
        messageBox.textContent = message || '';
        messageBox.className = message
            ? 'alert ' + (isError ? 'alert-danger' : 'alert-success')
            : 'alert d-none';
    }

    document.addEventListener('click', async function (event) {
        const requestButton = event.target.closest('[data-request-action]');
        const blockButton = event.target.closest('[data-friend-block]');
        const unfriendButton = event.target.closest('[data-friend-unfriend]');
        const unblockButton = event.target.closest('[data-friend-unblock]');
        const button = requestButton || blockButton || unfriendButton || unblockButton;
        if (!button) return;

        if (!tokenInput) {
            showMessage('Không tìm thấy mã xác thực. Hãy tải lại trang rồi thử lại.', true);
            return;
        }

        if (blockButton && !window.confirm('Bạn chắc chắn muốn chặn người này?')) return;
        if (unfriendButton && !window.confirm('Bạn chắc chắn muốn hủy kết bạn với người này?')) return;
        if (unblockButton && !window.confirm('Bạn muốn bỏ chặn người này?')) return;

        let values;
        if (requestButton) {
            values = { requestId: button.dataset.requestId };
        } else if (blockButton) {
            values = { friendId: button.dataset.friendBlock };
        } else if (unfriendButton) {
            values = { friendId: button.dataset.friendUnfriend };
        } else {
            values = { targetUserId: button.dataset.friendUnblock };
        }

        button.disabled = true;
        try {
            const response = await fetch(button.dataset.url, {
                method: 'POST',
                headers: { 'Content-Type': 'application/x-www-form-urlencoded; charset=UTF-8' },
                body: new URLSearchParams({ ...values, __RequestVerificationToken: tokenInput.value })
            });

            const contentType = response.headers.get('content-type') || '';
            const result = contentType.includes('application/json') ? await response.json() : null;
            if (!response.ok || !result || !result.success) {
                throw new Error((result && result.message) || 'Thao tác chưa thực hiện được.');
            }

            showMessage(result.message || 'Đã cập nhật.', false);
            if (blockButton || unblockButton) {
                setTimeout(function () { window.location.reload(); }, 450);
                return;
            }

            const row = requestButton
                ? button.closest('[data-request-row]')
                : button.closest('[data-friend-row]');
            if (row) {
                const list = row.parentElement;
                row.remove();
                if (list && list.children.length === 0) {
                    setTimeout(function () { window.location.reload(); }, 450);
                }
            }
        } catch (error) {
            showMessage(error.message || 'Có lỗi xảy ra. Vui lòng thử lại.', true);
            button.disabled = false;
        }
    });
})();
