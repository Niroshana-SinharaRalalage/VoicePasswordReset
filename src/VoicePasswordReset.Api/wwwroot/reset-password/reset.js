
const form = document.getElementById("resetForm");
const message = document.getElementById("message");

const newPasswordInput = document.getElementById("newPassword");
const confirmPasswordInput = document.getElementById("confirmPassword");
const submitButton = form.querySelector('button[type="submit"]');
const checkStatusButton = document.getElementById("checkStatusButton");

// Read the reset token from the URL fragment.
const hashParameters = new URLSearchParams(
    window.location.hash.substring(1)
);

const resetToken = hashParameters.get("token");

// Remove the token from the visible URL immediately.
if (window.location.hash) {
    history.replaceState(
        null,
        "",
        window.location.pathname
    );
}

// Keep the operation ID only in memory.
// Never store the reset token or password in browser storage.
let pendingOperationId = null;
let submissionInProgress = false;
let requiresReconciliation = false;

if (!resetToken) {
    form.hidden = true;
    message.textContent = "The reset link is invalid or missing.";
}

// Display a confirmed successful reset.
function showSuccess(result) {
    requiresReconciliation = false;
    pendingOperationId = null;

    message.textContent =
        result.message ||
        "Your password has been reset successfully.";

    form.hidden = true;
    checkStatusButton.hidden = true;
}

// Handle a confirmed password-policy failure.
// The user must use a new operation ID for a corrected password.
function handlePolicyFailure(result) {
    pendingOperationId = null;
    requiresReconciliation = false;

    message.textContent =
        result.message ||
        "Your password does not meet the required password policy. Please try another password.";

    checkStatusButton.hidden = true;
    submitButton.disabled = false;
}

// Check the status of the existing operation.
// This does not submit a password or create another operation.
async function checkResetStatus() {
    if (!resetToken || !pendingOperationId || submissionInProgress) {
        return;
    }

    submissionInProgress = true;
    submitButton.disabled = true;
    checkStatusButton.disabled = true;

    message.textContent = "Checking your password reset status...";

    try {
        const response = await fetch(
            `/api/password-reset/operations/${encodeURIComponent(pendingOperationId)}`,
            {
                method: "GET",
                headers: {
                    "Authorization": `ResetToken ${resetToken}`
                },
                cache: "no-store"
            }
        );

        const result = await response.json().catch(() => ({}));

        if (response.ok && result.code === "RESET_CONFIRMED") {
            showSuccess(result);
            return;
        }

        if (result.code === "PASSWORD_POLICY_FAILED") {
            handlePolicyFailure(result);
            return;
        }

        if (result.code === "RESET_PENDING") {
            requiresReconciliation = true;

            message.textContent =
                "Your password reset is still being processed. Check the status again shortly.";

            checkStatusButton.hidden = false;
            return;
        }

        if (result.code === "OPERATION_NOT_FOUND") {
            requiresReconciliation = true;

            message.textContent =
                "We could not find a recorded result for this operation. This does not prove that the reset failed. If you retry, enter the exact same password as before so the original operation ID can be reused.";

            checkStatusButton.hidden = false;
            return;
        }

        if (result.code === "TOKEN_ALREADY_USED") {
            requiresReconciliation = true;

            message.textContent =
                "This reset link has already been used, but this operation could not be confirmed. Please contact support.";

            checkStatusButton.hidden = true;
            return;
        }

        if (response.status === 401) {
            message.textContent =
                "The reset authorization could not be validated. Please use the original reset link.";

            checkStatusButton.hidden = true;
            return;
        }

        requiresReconciliation = true;

        message.textContent =
            "We could not confirm the reset status. Please check again.";

        checkStatusButton.hidden = false;
    }
    catch {
        requiresReconciliation = true;

        message.textContent =
            "The status service could not be reached. Your reset result is still unknown. Please check again.";

        checkStatusButton.hidden = false;
    }
    finally {
        submissionInProgress = false;
        checkStatusButton.disabled = false;

        if (!form.hidden) {
            submitButton.disabled = false;
        }
    }
}

// Submit the password reset.
form.addEventListener("submit", async (event) => {
    event.preventDefault();

    if (!resetToken || submissionInProgress) {
        return;
    }

    const newPassword = newPasswordInput.value;
    const confirmPassword = confirmPasswordInput.value;

    if (!newPassword || !confirmPassword) {
        message.textContent =
            "Please enter and confirm your new password.";
        return;
    }

    if (newPassword !== confirmPassword) {
        message.textContent = "Passwords do not match.";
        return;
    }

    // Reuse the existing ID after an uncertain result.
    // Generate a new ID only for a new logical operation.
    if (!pendingOperationId) {
        pendingOperationId = crypto.randomUUID();
    }

    submissionInProgress = true;
    submitButton.disabled = true;
    checkStatusButton.disabled = true;

    message.textContent = "Processing your password reset...";

    try {
        const response = await fetch(
            "/api/password-reset/complete",
            {
                method: "POST",
                headers: {
                    "Content-Type": "application/json"
                },
                body: JSON.stringify({
                    token: resetToken,
                    newPassword: newPassword,
                    operationId: pendingOperationId
                })
            }
        );

        const result = await response.json().catch(() => ({}));

        if (
            response.ok &&
            (
                result.code === "RESET_COMPLETED" ||
                result.code === "RESET_ALREADY_COMPLETED"
            )
        ) {
            showSuccess(result);
            return;
        }

        if (result.code === "PASSWORD_POLICY_FAILED") {
            handlePolicyFailure(result);
            return;
        }

        if (result.code === "INVALID_OR_EXPIRED_TOKEN") {
            message.textContent =
                result.message || "This reset link is invalid or has expired.";

            form.hidden = true;
            checkStatusButton.hidden = true;
            return;
        }

        // For conflicts, unexpected responses, and server errors,
        // ask the authoritative status endpoint about this same operation.
        requiresReconciliation = true;
        checkStatusButton.hidden = false;

        message.textContent =
            "We could not confirm the reset response. Checking the original operation...";

    }
    catch {
        // The server might have completed the reset.
        // Keep the original operation ID and reconcile it.
        requiresReconciliation = true;
        checkStatusButton.hidden = false;

        message.textContent =
            "The connection was interrupted. Checking whether the reset completed...";
    }
    finally {
        // Do not retain password values in the page after submission.
        newPasswordInput.value = "";
        confirmPasswordInput.value = "";

        submissionInProgress = false;
        submitButton.disabled = false;
        checkStatusButton.disabled = false;
    }

    if (requiresReconciliation) {
        await checkResetStatus();
    }
});

// Allow the user to check status again if the first check was inconclusive.
checkStatusButton.addEventListener("click", checkResetStatus);
