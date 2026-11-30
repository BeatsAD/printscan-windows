package bridge

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

// Retain test artifacts; this project does not perform directory cleanup.
func testDirectory(t *testing.T) string {
	t.Helper()
	path, err := os.MkdirTemp("", "DCP7180-bridge-test-")
	if err != nil {
		t.Fatal(err)
	}
	return path
}

type fixture struct {
	s        *Server
	t        *testing.T
	now      time.Time
	database string
}

func setup(t *testing.T) *fixture {
	f := &fixture{t: t, now: time.Now(), database: filepath.Join(testDirectory(t), "bridge.sqlite")}
	s, e := New(Options{AdminToken: strings.Repeat("a", 64), Database: f.database, Now: func() time.Time { return f.now }, PollWait: time.Millisecond})
	if e != nil {
		t.Fatal(e)
	}
	f.s = s
	t.Cleanup(func() { f.s.Close() })
	return f
}
func (f *fixture) call(method, path string, body any, admin bool, cookie *http.Cookie, extra map[string]string) *httptest.ResponseRecorder {
	var b bytes.Buffer
	if body != nil {
		json.NewEncoder(&b).Encode(body)
	}
	r := httptest.NewRequest(method, "http://phone.test"+path, &b)
	r.Header.Set("Content-Type", "application/json")
	r.Header.Set("Origin", "http://phone.test")
	if f.s.origin != "" {
		r.Header.Set("Origin", f.s.origin)
	}
	r.Header.Set("X-Scan-Request", "1")
	if admin {
		r.Header.Set("Authorization", "Bearer "+strings.Repeat("a", 64))
	}
	if cookie != nil {
		r.AddCookie(cookie)
	}
	for k, v := range extra {
		r.Header.Set(k, v)
	}
	w := httptest.NewRecorder()
	f.s.ServeHTTP(w, r)
	return w
}
func expect(t *testing.T, w *httptest.ResponseRecorder, status int) {
	t.Helper()
	if w.Code != status {
		t.Fatalf("got %d, wanted %d: %s", w.Code, status, w.Body.String())
	}
}
func object(t *testing.T, w *httptest.ResponseRecorder) map[string]any {
	t.Helper()
	var v map[string]any
	if e := json.Unmarshal(w.Body.Bytes(), &v); e != nil {
		t.Fatal(e)
	}
	return v
}
func (f *fixture) phone(name string) *http.Cookie {
	f.t.Helper()
	ticket := f.call("POST", "/control/tickets", nil, true, nil, nil)
	expect(f.t, ticket, 200)
	redeem := f.call("POST", "/api/pairings", map[string]string{"ticket": object(f.t, ticket)["ticket"].(string), "name": name}, false, nil, nil)
	expect(f.t, redeem, 200)
	p := object(f.t, redeem)
	id := p["id"].(string)
	claim := p["claim"].(string)
	expect(f.t, f.call("POST", "/control/pairings/"+id, map[string]bool{"approve": true}, true, nil, nil), 200)
	result := f.call("GET", "/api/pairings/"+id, nil, false, nil, map[string]string{"X-Pairing-Claim": claim})
	expect(f.t, result, 200)
	cookies := result.Result().Cookies()
	if len(cookies) != 1 {
		f.t.Fatal("expected paired session")
	}
	return cookies[0]
}
func (f *fixture) ready() {
	expect(f.t, f.call("POST", "/control/state", DeviceState{Ready: true, Message: "就绪"}, true, nil, nil), 200)
}
func params() Parameters {
	return Parameters{Source: "flatbed", Color: "color", Resolution: 300, Format: "pdf", PaperSize: "A4"}
}
func (f *fixture) create(c *http.Cookie, key string) string {
	w := f.call("POST", "/api/jobs", params(), false, c, map[string]string{"Idempotency-Key": key})
	expect(f.t, w, 202)
	return object(f.t, w)["id"].(string)
}
func TestPairingRequiresTicketMacApprovalAndClaim(t *testing.T) {
	f := setup(t)
	expect(t, f.call("GET", "/control/pairings", nil, false, nil, nil), 401)
	expect(t, f.call("GET", "/api/device", nil, false, nil, nil), 401)
	expect(t, f.call("POST", "/api/pairings", map[string]string{"ticket": "wrong", "name": "phone"}, false, nil, nil), 403)
	ticket := object(t, f.call("POST", "/control/tickets", nil, true, nil, nil))["ticket"].(string)
	w := f.call("POST", "/api/pairings", map[string]string{"ticket": ticket, "name": "phone"}, false, nil, nil)
	expect(t, w, 200)
	p := object(t, w)
	id := p["id"].(string)
	claim := p["claim"].(string)
	expect(t, f.call("GET", "/api/pairings/"+id, nil, false, nil, nil), 403)
	pending := f.call("GET", "/api/pairings/"+id, nil, false, nil, map[string]string{"X-Pairing-Claim": claim})
	expect(t, pending, 200)
	if len(pending.Result().Cookies()) != 0 {
		t.Fatal("cookie issued before Mac approval")
	}
	expect(t, f.call("POST", "/api/pairings", map[string]string{"ticket": ticket}, false, nil, nil), 403)
	expect(t, f.call("POST", "/control/pairings/"+id, map[string]bool{"approve": true}, false, nil, nil), 401)
	f.now = f.now.Add(3 * time.Minute)
	expect(t, f.call("POST", "/control/pairings/"+id, map[string]bool{"approve": true}, true, nil, nil), 404)
}
func TestConcurrentRetriesCreateOneJobAndIsolatePhones(t *testing.T) {
	f := setup(t)
	c := f.phone("one")
	other := f.phone("two")
	f.ready()
	key := strings.Repeat("k", 32)
	var wg sync.WaitGroup
	var mu sync.Mutex
	ids := map[string]bool{}
	for i := 0; i < 16; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			w := f.call("POST", "/api/jobs", params(), false, c, map[string]string{"Idempotency-Key": key})
			if w.Code != 200 && w.Code != 202 {
				t.Errorf("unexpected %d", w.Code)
				return
			}
			id := object(t, w)["id"].(string)
			mu.Lock()
			ids[id] = true
			mu.Unlock()
		}()
	}
	wg.Wait()
	if len(ids) != 1 {
		t.Fatalf("duplicate jobs: %d", len(ids))
	}
	var id string
	for v := range ids {
		id = v
	}
	expect(t, f.call("GET", "/api/jobs/"+id, nil, false, other, nil), 404)
	expect(t, f.call("POST", "/api/jobs", params(), false, c, map[string]string{"Idempotency-Key": strings.Repeat("n", 32)}), 409)
	p := params()
	p.Resolution = 600
	expect(t, f.call("POST", "/api/jobs", p, false, c, map[string]string{"Idempotency-Key": key}), 409)
}
func TestExpiresWithoutDelayedStartAndPendingCancel(t *testing.T) {
	f := setup(t)
	c := f.phone("one")
	f.ready()
	id := f.create(c, strings.Repeat("a", 32))
	f.now = f.now.Add(21 * time.Second)
	w := f.call("GET", "/api/jobs/"+id, nil, false, c, nil)
	expect(t, w, 200)
	if object(t, w)["status"] != "expired" {
		t.Fatal("old start request still live")
	}
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 409)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
	id = f.create(c, strings.Repeat("b", 32))
	expect(t, f.call("POST", "/api/jobs/"+id+"/cancel", nil, false, c, nil), 200)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
}
func TestStateOrderingArtifactsRangeAndRevocation(t *testing.T) {
	f := setup(t)
	c := f.phone("one")
	other := f.phone("two")
	f.ready()
	id := f.create(c, strings.Repeat("a", 32))
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", map[string]any{"status": "scanning", "sequence": 2, "pages": 0, "message": "扫描中", "files": []Artifact{}}, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", map[string]any{"status": "preparing", "sequence": 3, "pages": 0, "files": []Artifact{}}, true, nil, nil), 409)
	path := filepath.Join(testDirectory(t), "扫描.pdf")
	payload := []byte("%PDF-1.4\nexample result")
	if e := os.WriteFile(path, payload, 0600); e != nil {
		t.Fatal(e)
	}
	event := map[string]any{"status": "succeeded", "sequence": 4, "pages": 1, "message": "已保存到 Mac", "files": []Artifact{{Name: filepath.Base(path), Path: path}}}
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", event, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", event, true, nil, nil), 200)
	w := f.call("GET", "/api/jobs/"+id, nil, false, c, nil)
	expect(t, w, 200)
	if strings.Contains(w.Body.String(), path) {
		t.Fatal("private Mac path leaked")
	}
	expect(t, f.call("GET", "/api/jobs/"+id+"/files/0", nil, false, other, nil), 404)
	download := f.call("GET", "/api/jobs/"+id+"/files/0", nil, false, c, map[string]string{"Range": "bytes=0-3"})
	expect(t, download, 206)
	if download.Body.String() != "%PDF" {
		t.Fatal("range download corrupted")
	}
	expect(t, f.call("POST", "/control/revoke", nil, true, nil, nil), 200)
	expect(t, f.call("GET", "/api/jobs/"+id+"/files/0", nil, false, c, nil), 401)
}
func TestRestartPreservesOwnershipAndNeverReplaysAcceptedStart(t *testing.T) {
	f := setup(t)
	c := f.phone("one")
	f.ready()
	key := strings.Repeat("x", 32)
	id := f.create(c, key)
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	f.s.Close()
	s, e := New(Options{AdminToken: strings.Repeat("a", 64), Database: f.database, Now: func() time.Time { return f.now }, PollWait: time.Millisecond})
	if e != nil {
		t.Fatal(e)
	}
	f.s = s
	w := f.call("POST", "/api/jobs", params(), false, c, map[string]string{"Idempotency-Key": key})
	expect(t, w, 200)
	if object(t, w)["status"] != "interrupted" {
		t.Fatal("restart lost interrupted status")
	}
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
}
func TestCancellationDeliveryRequiresAcknowledgement(t *testing.T) {
	f := setup(t)
	c := f.phone("one")
	f.ready()
	id := f.create(c, strings.Repeat("x", 32))
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	expect(t, f.call("POST", "/api/jobs/"+id+"/cancel", nil, false, c, nil), 200)
	w := f.call("GET", "/control/next", nil, true, nil, nil)
	expect(t, w, 200)
	if object(t, w)["kind"] != "cancel" {
		t.Fatal("missing cancellation")
	}
	f.now = f.now.Add(3 * time.Second)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/cancel-ack", nil, true, nil, nil), 200)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
}
func TestCrossOriginWritesAndInvalidParametersRejected(t *testing.T) {
	f := setup(t)
	c := f.phone("one")
	f.ready()
	expect(t, f.call("POST", "/api/jobs", params(), false, c, map[string]string{"Origin": "https://attacker.example", "Idempotency-Key": strings.Repeat("x", 32)}), 403)
	p := params()
	p.Source = "shell"
	expect(t, f.call("POST", "/api/jobs", p, false, c, map[string]string{"Idempotency-Key": strings.Repeat("x", 32)}), 400)
	if len(f.s.jobs) != 0 {
		t.Fatal("invalid requests created a job")
	}
}

func TestNewTunnelRevokesOldOriginSessionsAndUsesSecureCookies(t *testing.T) {
	f := setup(t)
	c := f.phone("old phone")
	expect(t, f.call("POST", "/control/config", map[string]string{"origin": "https://new.trycloudflare.com"}, true, nil, nil), 200)
	expect(t, f.call("GET", "/api/device", nil, false, c, nil), 401)
	ticket := object(t, f.call("POST", "/control/tickets", nil, true, nil, nil))["ticket"].(string)
	redeem := f.call("POST", "/api/pairings", map[string]string{"ticket": ticket, "name": "new phone"}, false, nil, map[string]string{"Origin": "https://new.trycloudflare.com"})
	expect(t, redeem, 200)
	p := object(t, redeem)
	id := p["id"].(string)
	expect(t, f.call("POST", "/control/pairings/"+id, map[string]bool{"approve": true}, true, nil, nil), 200)
	response := f.call("GET", "/api/pairings/"+id, nil, false, nil, map[string]string{"X-Pairing-Claim": p["claim"].(string)})
	expect(t, response, 200)
	cookies := response.Result().Cookies()
	if len(cookies) != 1 || !cookies[0].Secure || !cookies[0].HttpOnly || cookies[0].SameSite != http.SameSiteStrictMode {
		t.Fatal("insecure public session cookie")
	}
}

func (f *fixture) restart() {
	f.t.Helper()
	if err := f.s.Close(); err != nil {
		f.t.Fatal(err)
	}
	s, err := New(Options{AdminToken: strings.Repeat("a", 64), Database: f.database, Now: func() time.Time { return f.now }, PollWait: time.Millisecond})
	if err != nil {
		f.t.Fatal(err)
	}
	f.s = s
}
func TestFixedOriginRestartPreservesApprovedPhoneAndExpiry(t *testing.T) {
	f := setup(t)
	origin := "https://printer-scan.example.ts.net"
	expect(t, f.call("POST", "/control/config", map[string]string{"origin": origin}, true, nil, nil), 200)
	cookie := f.phone("trusted phone")
	if !cookie.Secure || !cookie.HttpOnly || cookie.MaxAge != 30*24*3600 {
		t.Fatal("unsafe or changed cookie lifetime")
	}
	expires := f.s.sessions[digest(cookie.Value)].Expires
	for i := 0; i < 3; i++ {
		f.restart()
		if f.s.origin != origin {
			t.Fatal("trusted origin not restored")
		}
		expect(t, f.call("POST", "/control/config", map[string]string{"origin": origin}, true, nil, nil), 200)
		expect(t, f.call("GET", "/api/device", nil, false, cookie, nil), 200)
		if f.s.sessions[digest(cookie.Value)].Expires != expires {
			t.Fatal("restart renewed session lifetime")
		}
	}
	f.now = time.UnixMilli(expires)
	f.restart()
	expect(t, f.call("GET", "/api/device", nil, false, cookie, nil), 401)
}
func TestFixedOriginRevocationSurvivesRestart(t *testing.T) {
	f := setup(t)
	if err := f.s.ConfigureOrigin("https://printer-scan.example.ts.net"); err != nil {
		t.Fatal(err)
	}
	cookie := f.phone("revoked phone")
	expect(t, f.call("POST", "/control/revoke", nil, true, nil, nil), 200)
	f.restart()
	if err := f.s.ConfigureOrigin("https://printer-scan.example.ts.net"); err != nil {
		t.Fatal(err)
	}
	expect(t, f.call("GET", "/api/device", nil, false, cookie, nil), 401)
}
func TestOnePhoneCanBeRevokedAndRepairedWithoutAffectingOtherPhone(t *testing.T) {
	f := setup(t)
	origin := "https://printer-scan.example.ts.net"
	if err := f.s.ConfigureOrigin(origin); err != nil {
		t.Fatal(err)
	}
	a, b := f.phone("same name"), f.phone("same name")
	id := f.s.sessions[digest(a.Value)].ID
	path := "/control/sessions/" + id + "/revoke"
	expect(t, f.call("POST", path, nil, false, a, nil), 401)
	r := httptest.NewRequest("POST", origin+path, nil)
	w := httptest.NewRecorder()
	f.s.PublicHandler(origin).ServeHTTP(w, r)
	expect(t, w, 404)
	expect(t, f.call("POST", "/control/sessions/missing/revoke", nil, true, nil, nil), 404)
	expect(t, f.call("POST", path, nil, true, nil, nil), 200)
	expect(t, f.call("POST", path, nil, true, nil, nil), 200)
	expect(t, f.call("GET", "/api/device", nil, false, a, nil), 401)
	expect(t, f.call("GET", "/api/device", nil, false, b, nil), 200)
	f.restart()
	if err := f.s.ConfigureOrigin(origin); err != nil {
		t.Fatal(err)
	}
	expect(t, f.call("GET", "/api/device", nil, false, a, nil), 401)
	var phones []map[string]string
	if err := json.Unmarshal(f.call("GET", "/control/sessions", nil, true, nil, nil).Body.Bytes(), &phones); err != nil {
		t.Fatal(err)
	}
	if len(phones) != 1 || phones[0]["id"] != f.s.sessions[digest(b.Value)].ID {
		t.Fatalf("unexpected remaining sessions: %+v", phones)
	}
	newA := f.phone("same name")
	expect(t, f.call("GET", "/api/device", nil, false, newA, nil), 200)
	expect(t, f.call("GET", "/api/device", nil, false, b, nil), 200)
	expect(t, f.call("GET", "/api/device", nil, false, a, nil), 401)
	first := f.call("GET", "/control/sessions", nil, true, nil, nil).Body.String()
	for range 12 {
		if next := f.call("GET", "/control/sessions", nil, true, nil, nil).Body.String(); next != first {
			t.Fatal("device list order changed")
		}
	}
}

func TestOriginChangeDoesNotTransferTrustOrRestoreOldSessions(t *testing.T) {
	f := setup(t)
	first := "https://printer-scan.first.ts.net"
	if err := f.s.ConfigureOrigin(first); err != nil {
		t.Fatal(err)
	}
	cookie := f.phone("old origin phone")
	f.restart()
	if err := f.s.ConfigureOrigin("https://printer-scan.second.ts.net"); err != nil {
		t.Fatal(err)
	}
	expect(t, f.call("GET", "/api/device", nil, false, cookie, nil), 401)
	f.restart()
	if err := f.s.ConfigureOrigin(first); err != nil {
		t.Fatal(err)
	}
	expect(t, f.call("GET", "/api/device", nil, false, cookie, nil), 401)
}
func TestPublicListenerNeverExposesDesktopControl(t *testing.T) {
	f := setup(t)
	origin := "https://printer-scan.example.ts.net"
	if err := f.s.ConfigureOrigin(origin); err != nil {
		t.Fatal(err)
	}
	cookie := f.phone("owner")
	handler := f.s.PublicHandler(origin)
	for _, path := range []string{"/control/config", "/control/sessions", "/control/revoke", "/control%2fconfig", "/control"} {
		r := httptest.NewRequest("GET", origin+path, nil)
		r.Header.Set("Authorization", "Bearer "+strings.Repeat("a", 64))
		r.Header.Set("X-Forwarded-For", "127.0.0.1")
		w := httptest.NewRecorder()
		handler.ServeHTTP(w, r)
		expect(t, w, 404)
	}
	r := httptest.NewRequest("GET", origin+"/api/device", nil)
	r.AddCookie(cookie)
	w := httptest.NewRecorder()
	handler.ServeHTTP(w, r)
	expect(t, w, 200)
	r = httptest.NewRequest("GET", "https://attacker.test/api/device", nil)
	r.AddCookie(cookie)
	w = httptest.NewRecorder()
	handler.ServeHTTP(w, r)
	expect(t, w, 421)
}
func TestFailedOriginPersistenceDoesNotAlterLiveTrust(t *testing.T) {
	f := setup(t)
	origin := "https://printer-scan.example.ts.net"
	if err := f.s.ConfigureOrigin(origin); err != nil {
		t.Fatal(err)
	}
	cookie := f.phone("trusted phone")
	expires := f.s.sessions[digest(cookie.Value)].Expires
	f.s.db.Exec("CREATE TRIGGER reject_origin BEFORE UPDATE ON records WHEN OLD.kind='config' BEGIN SELECT RAISE(ABORT,'disk simulation'); END")
	if err := f.s.ConfigureOrigin("https://printer-scan.changed.ts.net"); err == nil {
		t.Fatal("expected persistence failure")
	}
	if f.s.origin != origin || f.s.sessions[digest(cookie.Value)].Expires != expires {
		t.Fatal("memory changed after failed transaction")
	}
	f.restart()
	if f.s.origin != origin || f.s.sessions[digest(cookie.Value)].Expires != expires {
		t.Fatal("partial revocation persisted")
	}
	expect(t, f.call("GET", "/api/device", nil, false, cookie, nil), 200)
}
