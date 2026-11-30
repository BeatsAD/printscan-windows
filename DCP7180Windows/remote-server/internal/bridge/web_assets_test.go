package bridge

import (
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func TestPhoneWebModulesWorkerAndIconsAreEmbedded(t *testing.T) {
	f := setup(t)
	for _, item := range []struct{ path, contentType string }{
		{"/", "text/html"}, {"/app.js", "javascript"}, {"/ui.js", "javascript"},
		{"/pdf-preview.mjs", "javascript"}, {"/style.css", "text/css"},
		{"/icons/flatbed.svg", "image/svg+xml"}, {"/icons/clock.svg", "image/svg+xml"},
		{"/vendor/pdfjs/pdf.min.mjs", "javascript"}, {"/vendor/pdfjs/pdf.worker.min.mjs", "javascript"},
	} {
		w := f.call("GET", item.path, nil, false, nil, nil)
		expect(t, w, http.StatusOK)
		if len(w.Body.Bytes()) == 0 || !strings.Contains(w.Header().Get("Content-Type"), item.contentType) {
			t.Fatalf("missing embedded web asset or wrong MIME: %s", item.path)
		}
		if !strings.Contains(w.Header().Get("Content-Security-Policy"), "worker-src 'self'") {
			t.Fatal("same-origin PDF worker policy missing")
		}
		head := f.call("HEAD", item.path, nil, false, nil, nil)
		expect(t, head, http.StatusOK)
		if head.Body.Len() != 0 || head.Header().Get("Content-Length") != strconv.Itoa(w.Body.Len()) {
			t.Fatalf("HEAD mismatch: %s", item.path)
		}
	}
	for _, p := range []string{"/dependency-lock.json", "/vendor/../server.go", "/icons/../app.js", "/icons/no-such.svg"} {
		expect(t, f.call("GET", p, nil, false, nil, nil), http.StatusNotFound)
	}
	expect(t, f.call("GET", "/control/state", nil, false, nil, nil), http.StatusUnauthorized)
}

func TestPhoneFileHeadRetainsOwnershipAndRange(t *testing.T) {
	f := setup(t)
	cookie := f.phone("Head and preview phone")
	f.ready()
	id := f.create(cookie, "head-preview-file-key-123")
	file := filepath.Join(testDirectory(t), "scan.pdf")
	data := []byte("%PDF-1.4\npreview fixture original bytes\n%%EOF")
	if err := os.WriteFile(file, data, 0600); err != nil {
		t.Fatal(err)
	}
	f.s.jobs[id].Files = []Artifact{{Name: "scan.pdf", Path: file}}
	url := "/api/jobs/" + id + "/files/0"
	head := f.call("HEAD", url, nil, false, cookie, nil)
	expect(t, head, http.StatusOK)
	if head.Body.Len() != 0 || head.Header().Get("Content-Length") != strconv.Itoa(len(data)) {
		t.Fatal("file HEAD must check availability without returning the file")
	}
	rangeResponse := f.call("GET", url, nil, false, cookie, map[string]string{"Range": "bytes=0-7"})
	expect(t, rangeResponse, http.StatusPartialContent)
	if rangeResponse.Body.String() != string(data[:8]) {
		t.Fatal("preview range changed the original bytes")
	}
	download := f.call("GET", url+"?download=1", nil, false, cookie, nil)
	expect(t, download, http.StatusOK)
	if download.Body.String() != string(data) || !strings.HasPrefix(download.Header().Get("Content-Disposition"), "attachment") {
		t.Fatal("original attachment download changed")
	}
	expect(t, f.call("HEAD", url, nil, false, nil, nil), http.StatusUnauthorized)
	other := f.phone("Another phone")
	expect(t, f.call("HEAD", url, nil, false, other, nil), http.StatusNotFound)
	expect(t, f.call("GET", url, nil, false, other, nil), http.StatusNotFound)
}
