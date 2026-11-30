package bridge

import (
	"bytes"
	"compress/gzip"
	"crypto/sha256"
	"fmt"
	"io/fs"
	"mime"
	"net/http"
	"path"
	"strconv"
	"strings"
	"sync"
	"time"
)

type cachedWebAsset struct {
	data, compressed     []byte
	contentType, version string
}

var webAssetCache sync.Map

func loadWebAsset(name string) (*cachedWebAsset, error) {
	if cached, ok := webAssetCache.Load(name); ok {
		return cached.(*cachedWebAsset), nil
	}
	data, err := web.ReadFile("web/" + name)
	if err != nil {
		return nil, err
	}
	asset := &cachedWebAsset{data: data, contentType: mime.TypeByExtension(path.Ext(name)), version: fmt.Sprintf("%x", sha256.Sum256(data))}
	if path.Ext(name) == ".mjs" {
		asset.contentType = "text/javascript; charset=utf-8"
	}
	if asset.contentType == "" {
		asset.contentType = "application/octet-stream"
	}
	if len(data) >= 1024 {
		var buffer bytes.Buffer
		writer := gzip.NewWriter(&buffer)
		_, writeErr := writer.Write(data)
		closeErr := writer.Close()
		if writeErr == nil && closeErr == nil && buffer.Len() < len(data) {
			asset.compressed = buffer.Bytes()
		}
	}
	cached, _ := webAssetCache.LoadOrStore(name, asset)
	return cached.(*cachedWebAsset), nil
}

func acceptsGzip(header string) bool {
	gzipQuality, wildcardQuality := -1.0, 0.0
	for _, encoding := range strings.Split(header, ",") {
		parts := strings.Split(encoding, ";")
		quality := 1.0
		for _, parameter := range parts[1:] {
			key, value, ok := strings.Cut(strings.TrimSpace(parameter), "=")
			if ok && strings.EqualFold(key, "q") {
				parsed, err := strconv.ParseFloat(value, 64)
				if err != nil || !(parsed >= 0 && parsed <= 1) {
					quality = 0
				} else {
					quality = parsed
				}
			}
		}
		switch strings.ToLower(strings.TrimSpace(parts[0])) {
		case "gzip":
			gzipQuality = quality
		case "*":
			wildcardQuality = quality
		}
	}
	if gzipQuality >= 0 {
		return gzipQuality > 0
	}
	return wildcardQuality > 0
}

// Only product web assets are public; desktop control and scan files keep their
// own authenticated handlers. Embedded names are never resolved on the disk.
func isWebPath(urlPath string) bool {
	name := strings.TrimPrefix(urlPath, "/")
	if name == "" {
		return true
	}
	if !fs.ValidPath(name) {
		return false
	}
	switch name {
	case "app.js", "ui.js", "style.css", "pdf-preview.mjs":
		return true
	}
	return strings.HasPrefix(name, "icons/") || strings.HasPrefix(name, "vendor/pdfjs/")
}

func serveWeb(w http.ResponseWriter, r *http.Request) {
	name := strings.TrimPrefix(r.URL.Path, "/")
	if name == "" {
		name = "index.html"
	}
	asset, err := loadWebAsset(name)
	if err != nil {
		http.NotFound(w, r)
		return
	}
	data, etag := asset.data, asset.version
	if len(asset.compressed) > 0 {
		w.Header().Set("Vary", "Accept-Encoding")
		if acceptsGzip(r.Header.Get("Accept-Encoding")) {
			data, etag = asset.compressed, etag+"-gzip"
			w.Header().Set("Content-Encoding", "gzip")
		}
	}
	if name != "index.html" {
		w.Header().Set("Cache-Control", "public, max-age=0, must-revalidate")
		if r.URL.Query().Get("v") == asset.version[:16] {
			w.Header().Set("Cache-Control", "public, max-age=31536000, immutable")
		}
	}
	w.Header().Set("Content-Type", asset.contentType)
	w.Header().Set("ETag", `"`+etag+`"`)
	w.Header().Set("Content-Length", strconv.Itoa(len(data)))
	http.ServeContent(w, r, name, time.Time{}, bytes.NewReader(data))
}
