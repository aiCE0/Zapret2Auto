package engine

import (
	"errors"
	"os"
	"path/filepath"

	"golang.org/x/sys/windows"
)

// ErrAlreadyRunning — движок уже запущен другим процессом.
var ErrAlreadyRunning = errors.New("another z2k-warpd is already running")

// Windows port: LockFileEx gives the same exclusive, auto-released cross-process lock
// that flock provides on Linux. Original Linux implementation: lock.go.linux-original.
func acquireLock(path string) (func(), error) {
	if err := os.MkdirAll(filepath.Dir(path), 0755); err != nil {
		return nil, err
	}
	f, err := os.OpenFile(path, os.O_CREATE|os.O_RDWR, 0644)
	if err != nil {
		return nil, err
	}
	h := windows.Handle(f.Fd())
	var ov windows.Overlapped
	err = windows.LockFileEx(h, windows.LOCKFILE_EXCLUSIVE_LOCK|windows.LOCKFILE_FAIL_IMMEDIATELY, 0, 1, 0, &ov)
	if err != nil {
		f.Close()
		return nil, ErrAlreadyRunning
	}
	return func() {
		var unlock windows.Overlapped
		windows.UnlockFileEx(h, 0, 1, 0, &unlock)
		f.Close()
	}, nil
}