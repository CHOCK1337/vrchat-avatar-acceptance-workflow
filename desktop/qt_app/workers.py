"""Background QThreadPool worker helper keeping active runnables alive safely."""
from __future__ import annotations

import traceback
from typing import Any, Callable

from PySide6.QtCore import QObject, QRunnable, QThreadPool, Signal, Slot
from shiboken6 import isValid

_ACTIVE_WORKERS: set["_Worker"] = set()


class _WorkerSignals(QObject):
    succeeded = Signal(object)
    failed = Signal(object)
    finished = Signal()


class _Worker(QRunnable):
    def __init__(self, fn: Callable[..., Any], args: tuple[Any, ...], kwargs: dict[str, Any]) -> None:
        super().__init__()
        self.setAutoDelete(True)
        self._fn = fn
        self._args = args
        self._kwargs = kwargs
        self.signals = _WorkerSignals()

    @Slot()
    def run(self) -> None:
        try:
            result = self._fn(*self._args, **self._kwargs)
        except Exception as exc:
            if isValid(self.signals):
                self.signals.failed.emit((exc, traceback.format_exc()))
        else:
            if isValid(self.signals):
                self.signals.succeeded.emit(result)
        finally:
            # QApplication may already have destroyed the signal relay during shutdown.
            if isValid(self.signals):
                self.signals.finished.emit()


def run_async(
    fn: Callable[..., Any],
    *args: Any,
    on_success: Callable[[Any], None] | None = None,
    on_error: Callable[[Exception], None] | None = None,
    on_finally: Callable[[], None] | None = None,
    owner: QObject | None = None,
    **kwargs: Any,
) -> QRunnable:
    """Run fn on QThreadPool and deliver callbacks on the GUI thread.

    Retains a Python reference to the worker until completion and skips callbacks
    cleanly if owner has already been destroyed.
    """
    worker = _Worker(fn, args, kwargs)
    _ACTIVE_WORKERS.add(worker)

    def _owner_alive() -> bool:
        if owner is None:
            return True
        try:
            return isValid(owner)
        except Exception:
            return False

    def _handle_success(result: Any) -> None:
        if on_success is not None and _owner_alive():
            on_success(result)

    def _handle_error(payload: Any) -> None:
        if on_error is not None and _owner_alive():
            exc = payload[0] if isinstance(payload, tuple) else payload
            on_error(exc)

    def _handle_done() -> None:
        _ACTIVE_WORKERS.discard(worker)
        if on_finally is not None and _owner_alive():
            on_finally()

    worker.signals.succeeded.connect(_handle_success)
    worker.signals.failed.connect(_handle_error)
    worker.signals.finished.connect(_handle_done)
    QThreadPool.globalInstance().start(worker)
    return worker
