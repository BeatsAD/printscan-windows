package bridge

import (
	"bytes"
	"compress/gzip"
	"crypto/sha256"
	"fmt"
	"io"
	"net/http"
	"strconv"
	"strings"
	"testing"
)

func TestPDFEngineCompressionAndVersionedCache(t *testing.T) {
	f := setup(t)
	var rawBytes, compressedBytes int
	for _, name := range []string{"vendor/pdfjs/pdf.min.mjs", "vendor/pdfjs/pdf.worker.min.mjs"} {
		raw, err := web.ReadFile("web/" + name)
		if err != nil {
			t.Fatal(err)
		}
		hash := fmt.Sprintf("%x", sha256.Sum256(raw))
		url := "/" + name + "?v=" + hash[:16]
		compressed := f.call("GET", url, nil, false, nil, map[string]string{"Accept-Encoding": "gzip"})
		expect(t, compressed, http.StatusOK)
		if compressed.Header().Get("Content-Encoding") != "gzip" || !strings.Contains(compressed.Header().Get("Vary"), "Accept-Encoding") {
			t.Fatal("PDF engine must negotiate gzip")
		}
		if compressed.Header().Get("Cache-Control") != "public, max-age=31536000, immutable" {
			t.Fatal("content-versioned public engine must be cacheable")
		}
		reader, err := gzip.NewReader(bytes.NewReader(compressed.Body.Bytes()))
		if err != nil {
			t.Fatal(err)
		}
		decoded, err := io.ReadAll(reader)
		reader.Close()
		if err != nil || !bytes.Equal(decoded, raw) {
			t.Fatal("gzip changed engine bytes")
		}
		if compressed.Body.Len() >= len(raw)/2 {
			t.Fatal("engine compression did not reduce transfer size")
		}
		rawBytes += len(raw)
		compressedBytes += compressed.Body.Len()
		etag := compressed.Header().Get("ETag")
		if etag == "" {
			t.Fatal("engine validator missing")
		}
		cached := f.call("GET", url, nil, false, nil, map[string]string{"Accept-Encoding": "gzip", "If-None-Match": etag})
		expect(t, cached, http.StatusNotModified)
		if cached.Body.Len() != 0 {
			t.Fatal("304 sent another engine body")
		}
		head := f.call("HEAD", url, nil, false, nil, map[string]string{"Accept-Encoding": "gzip"})
		expect(t, head, http.StatusOK)
		if head.Body.Len() != 0 || head.Header().Get("Content-Length") != strconv.Itoa(compressed.Body.Len()) {
			t.Fatal("compressed HEAD length mismatch")
		}
		identity := f.call("GET", url, nil, false, nil, map[string]string{"Accept-Encoding": "gzip;q=0, *;q=1", "If-None-Match": etag})
		expect(t, identity, http.StatusOK)
		if identity.Header().Get("Content-Encoding") != "" || !bytes.Equal(identity.Body.Bytes(), raw) || identity.Header().Get("ETag") == etag {
			t.Fatal("identity negotiation or variant validator mismatch")
		}
		stale := f.call("GET", "/"+name+"?v=old-version", nil, false, nil, nil)
		if strings.Contains(stale.Header().Get("Cache-Control"), "immutable") {
			t.Fatal("wrong content version must not get immutable caching")
		}
	}
	t.Logf("PDF engine transfer bytes: %d -> %d", rawBytes, compressedBytes)
}

func TestOnlyPublicAssetsCanBeCached(t *testing.T) {
	f := setup(t)
	for _, url := range []string{"/", "/api/device", "/api/jobs/private/files/0", "/vendor/pdfjs/missing.mjs"} {
		response := f.call("GET", url, nil, false, nil, nil)
		if response.Header().Get("Cache-Control") != "no-store" {
			t.Fatalf("private/shell/error response became cacheable: %s", url)
		}
	}
	ui := f.call("GET", "/ui.js", nil, false, nil, nil)
	expect(t, ui, http.StatusOK)
	if ui.Header().Get("Cache-Control") != "public, max-age=0, must-revalidate" {
		t.Fatal("mutable UI must revalidate on next visit")
	}
	cached := f.call("GET", "/ui.js", nil, false, nil, map[string]string{"If-None-Match": ui.Header().Get("ETag")})
	expect(t, cached, http.StatusNotModified)
}
