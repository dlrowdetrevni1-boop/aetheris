#pragma once
#include <windows.h>
#include <utility>

namespace dlrow {

class unique_handle {
public:
    unique_handle() noexcept = default;
    explicit unique_handle(HANDLE handle) noexcept : handle_(handle) {}
    ~unique_handle() noexcept { reset(); }

    unique_handle(const unique_handle&) = delete;
    unique_handle& operator=(const unique_handle&) = delete;

    unique_handle(unique_handle&& other) noexcept : handle_(std::exchange(other.handle_, nullptr)) {}
    unique_handle& operator=(unique_handle&& other) noexcept {
        if (this != &other) reset(std::exchange(other.handle_, nullptr));
        return *this;
    }

    HANDLE get() const noexcept { return handle_; }
    bool valid() const noexcept { return handle_ && handle_ != INVALID_HANDLE_VALUE; }
    void reset(HANDLE handle = nullptr) noexcept {
        if (valid()) CloseHandle(handle_);
        handle_ = handle;
    }

private:
    HANDLE handle_{nullptr};
};

struct service_handle {
    SC_HANDLE value{nullptr};
    service_handle() noexcept = default;
    explicit service_handle(SC_HANDLE h) noexcept : value(h) {}
    ~service_handle() noexcept { if (value) CloseServiceHandle(value); }
    service_handle(const service_handle&) = delete;
    service_handle& operator=(const service_handle&) = delete;
    service_handle(service_handle&& other) noexcept : value(std::exchange(other.value, nullptr)) {}
    service_handle& operator=(service_handle&& other) noexcept {
        if (this != &other) { if (value) CloseServiceHandle(value); value = std::exchange(other.value, nullptr); }
        return *this;
    }
    explicit operator bool() const noexcept { return value != nullptr; }
};

}
