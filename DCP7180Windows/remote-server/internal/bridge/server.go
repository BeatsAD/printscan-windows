// Package bridge serves the phone UI on loopback. Only an authenticated电脑
// process can take jobs or register artifacts; the tunnel exposes the phone API.
package bridge

import (
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"database/sql"
	"embed"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"mime"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"

	_ "modernc.org/sqlite"
)

//go:embed web/*
var web embed.FS

type Options struct {
	AdminToken string
	Database   string
	Now        func() time.Time
	PollWait   time.Duration
}
type Parameters struct {
	Source     string `json:"source"`
	Color      string `json:"color"`
	Resolution int    `json:"resolution"`
	Format     string `json:"format"`
	PaperSize  string `json:"paperSize"`
}

func (p Parameters) Valid() bool {
	return (p.Source == "flatbed" || p.Source == "feeder") &&
		(p.Color == "color" || p.Color == "gray") &&
		(p.Resolution == 150 || p.Resolution == 300 || p.Resolution == 600) &&
		(p.Format == "pdf" || p.Format == "jpeg") && p.PaperSize == "A4"
}

type Artifact struct {
	Name string `json:"name"`
	Path string `json:"path,omitempty"`
}
type Job struct {
	ID                 string     `json:"id"`
	SessionID          string     `json:"-"`
	RequestKey         string     `json:"-"`
	Parameters         Parameters `json:"parameters"`
	Status             string     `json:"status"`
	Pages              int        `json:"pages"`
	Message            string     `json:"message"`
	Sequence           int        `json:"sequence"`
	CreatedAt          int64      `json:"createdAt"`
	ExpiresAt          int64      `json:"expiresAt"`
	Files              []Artifact `json:"files"`
	CancelRequested    bool       `json:"cancelRequested"`
	CancelDelivered    bool       `json:"-"`
	LastCancelDelivery int64      `json:"-"`
	LastStartDelivery  int64      `json:"-"`
}

// Private persistence fields must survive a restart without appearing in phone responses.
type storedJob struct {
	Job             Job    `json:"job"`
	SessionID       string `json:"sessionID"`
	RequestKey      string `json:"requestKey"`
	CancelDelivered bool   `json:"cancelDelivered"`
}
type DeviceState struct {
	Ready    bool   `json:"ready"`
	Busy     bool   `json:"busy"`
	Message  string `json:"message"`
	Name     string `json:"name"`
	LastSeen int64  `json:"lastSeen"`
}
type Session struct {
	ID      string `json:"id"`
	Name    string `json:"name"`
	Hash    string `json:"hash"`
	Expires int64  `json:"expires"`
}
type pairing struct {
	ID           string `json:"id"`
	Name         string `json:"name"`
	Status       string `json:"status"`
	Expires      int64  `json:"expires"`
	ClaimHash    string `json:"-"`
	SessionToken string `json:"-"`
}
type Server struct {
	mu           sync.Mutex
	db           *sql.DB
	admin        string
	now          func() time.Time
	wait         time.Duration
	origin       string
	state        DeviceState
	jobs         map[string]*Job
	sessions     map[string]Session
	pairings     map[string]*pairing
	tickets      map[string]int64
	changed      chan struct{}
	pairAttempts int
	pairWindow   int64
}

func Token() string {
	b := make([]byte, 32)
	if _, err := rand.Read(b); err != nil {
		panic(err)
	}
	return hex.EncodeToString(b)
}
func digest(s string) string { b := sha256.Sum256([]byte(s)); return hex.EncodeToString(b[:]) }
func New(o Options) (*Server, error) {
	if len(o.AdminToken) < 32 {
		return nil, errors.New("admin token must have at least 32 characters")
	}
	if o.Now == nil {
		o.Now = time.Now
	}
	if o.PollWait == 0 {
		o.PollWait = 25 * time.Second
	}
	db, err := sql.Open("sqlite", o.Database)
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	if _, err = db.Exec("CREATE TABLE IF NOT EXISTS records(kind TEXT NOT NULL,id TEXT NOT NULL,body BLOB NOT NULL,PRIMARY KEY(kind,id))"); err != nil {
		db.Close()
		return nil, err
	}
	s := &Server{db: db, admin: o.AdminToken, now: o.Now, wait: o.PollWait, jobs: map[string]*Job{}, sessions: map[string]Session{}, pairings: map[string]*pairing{}, tickets: map[string]int64{}, changed: make(chan struct{})}
	rows, err := db.Query("SELECT kind,body FROM records")
	if err != nil {
		db.Close()
		return nil, err
	}
	for rows.Next() {
		var kind string
		var body []byte
		if err = rows.Scan(&kind, &body); err != nil {
			break
		}
		switch kind {
		case "job":
			var j storedJob
			if err = json.Unmarshal(body, &j); err != nil {
				break
			}
			j.Job.SessionID = j.SessionID
			j.Job.RequestKey = j.RequestKey
			j.Job.CancelDelivered = j.CancelDelivered
			if !terminal(j.Job.Status) {
				j.Job.Status = "interrupted"
				j.Job.Message = "服务已重启，请在电脑核对任务结果。"
			}
			s.jobs[j.Job.ID] = &j.Job
		case "session":
			var v Session
			if err = json.Unmarshal(body, &v); err != nil {
				break
			}
			s.sessions[v.Hash] = v
		case "config":
			var v struct {
				Origin string `json:"origin"`
			}
			if err = json.Unmarshal(body, &v); err != nil {
				break
			}
			s.origin = v.Origin
		}
		if err != nil {
			break
		}
	}
	if err == nil {
		err = rows.Err()
	}
	rows.Close()
	if err != nil {
		db.Close()
		return nil, err
	}
	for _, j := range s.jobs {
		if err = s.saveJob(j); err != nil {
			db.Close()
			return nil, err
		}
	}
	return s, nil
}
func (s *Server) Close() error { return s.db.Close() }
func (s *Server) save(kind, id string, v any) error {
	b, e := json.Marshal(v)
	if e != nil {
		return e
	}
	_, e = s.db.Exec("INSERT INTO records(kind,id,body) VALUES(?,?,?) ON CONFLICT(kind,id) DO UPDATE SET body=excluded.body", kind, id, b)
	return e
}
func (s *Server) saveJob(j *Job) error {
	return s.save("job", j.ID, storedJob{Job: *j, SessionID: j.SessionID, RequestKey: j.RequestKey, CancelDelivered: j.CancelDelivered})
}
func (s *Server) signal() { close(s.changed); s.changed = make(chan struct{}) }
func terminal(v string) bool {
	switch v {
	case "succeeded", "partial", "failed", "cancelled", "expired", "interrupted":
		return true
	}
	return false
}
func stage(v string) int {
	switch v {
	case "pending":
		return 0
	case "accepted":
		return 1
	case "preparing":
		return 2
	case "scanning":
		return 3
	case "saving":
		return 4
	}
	if terminal(v) {
		return 5
	}
	return -1
}
func phoneJob(j *Job) Job {
	v := *j
	v.Files = append([]Artifact{}, j.Files...)
	for i := range v.Files {
		v.Files[i].Path = ""
	}
	return v
}
func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	json.NewEncoder(w).Encode(v)
}
func fail(w http.ResponseWriter, status int, msg string) {
	writeJSON(w, status, map[string]string{"error": msg})
}
func decode(w http.ResponseWriter, r *http.Request, v any) bool {
	return decodeLimited(w, r, v, 32768)
}
func decodeLimited(w http.ResponseWriter, r *http.Request, v any, limit int64) bool {
	r.Body = http.MaxBytesReader(w, r.Body, limit)
	d := json.NewDecoder(r.Body)
	d.DisallowUnknownFields()
	if err := d.Decode(v); err != nil {
		fail(w, 400, "请求格式无效。")
		return false
	}
	if err := d.Decode(&struct{}{}); err != io.EOF {
		fail(w, 400, "请求包含多余内容。")
		return false
	}
	return true
}
func (s *Server) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	w.Header().Set("Referrer-Policy", "no-referrer")
	w.Header().Set("X-Frame-Options", "DENY")
	w.Header().Set("Content-Security-Policy", "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; worker-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'")
	if strings.HasPrefix(r.URL.Path, "/control/") {
		supplied := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
		if subtle.ConstantTimeCompare([]byte(supplied), []byte(s.admin)) != 1 {
			fail(w, 401, "未授权。")
			return
		}
		s.control(w, r)
		return
	}
	if r.Method != "GET" && r.Method != "HEAD" {
		s.mu.Lock()
		origin := s.origin
		s.mu.Unlock()
		if origin == "" {
			origin = "http://" + r.Host
		}
		if r.Header.Get("Origin") != origin || r.Header.Get("X-Scan-Request") != "1" {
			fail(w, 403, "请从扫描网页操作。")
			return
		}
	}
	switch {
	case r.Method == "GET" && r.URL.Path == "/health":
		writeJSON(w, 200, map[string]bool{"ok": true})
	case r.Method == "POST" && r.URL.Path == "/api/pairings":
		s.redeem(w, r)
	case r.Method == "GET" && strings.HasPrefix(r.URL.Path, "/api/pairings/"):
		s.pairResult(w, r)
	case strings.HasPrefix(r.URL.Path, "/api/"):
		s.phone(w, r)
	case (r.Method == "GET" || r.Method == "HEAD") && isWebPath(r.URL.Path):
		serveWeb(w, r)
	default:
		http.NotFound(w, r)
	}
}
func (s *Server) redeem(w http.ResponseWriter, r *http.Request) {
	var body struct {
		Ticket string `json:"ticket"`
		Name   string `json:"name"`
	}
	if !decode(w, r, &body) {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	now := s.now().UnixMilli()
	if now-s.pairWindow > 60000 {
		s.pairAttempts = 0
		s.pairWindow = now
	}
	s.pairAttempts++
	if s.pairAttempts > 20 {
		fail(w, 429, "配对请求过多，请稍后重试。")
		return
	}
	hash := digest(body.Ticket)
	expiry, ok := s.tickets[hash]
	if !ok || now > expiry {
		fail(w, 403, "二维码已使用或过期，请在电脑重新生成。")
		return
	}
	delete(s.tickets, hash)
	name := strings.TrimSpace(body.Name)
	if len([]rune(name)) > 40 {
		name = string([]rune(name)[:40])
	}
	if name == "" {
		name = "手机浏览器"
	}
	claim := Token()
	p := &pairing{ID: Token(), Name: name, Status: "pending", Expires: expiry, ClaimHash: digest(claim)}
	s.pairings[p.ID] = p
	s.signal()
	writeJSON(w, 200, map[string]any{"id": p.ID, "claim": claim, "status": p.Status})
}
func (s *Server) pairResult(w http.ResponseWriter, r *http.Request) {
	id := strings.TrimPrefix(r.URL.Path, "/api/pairings/")
	s.mu.Lock()
	defer s.mu.Unlock()
	p := s.pairings[id]
	if p == nil || p.ClaimHash != digest(r.Header.Get("X-Pairing-Claim")) || s.now().UnixMilli() > p.Expires {
		fail(w, 403, "配对已失效，请重新扫码。")
		return
	}
	if p.Status == "approved" {
		http.SetCookie(w, &http.Cookie{Name: "scan_session", Value: p.SessionToken, Path: "/", HttpOnly: true, Secure: s.origin != "", SameSite: http.SameSiteStrictMode, MaxAge: 30 * 24 * 3600})
	}
	writeJSON(w, 200, map[string]string{"status": p.Status})
}
func (s *Server) session(r *http.Request) (Session, bool) {
	c, e := r.Cookie("scan_session")
	if e != nil {
		return Session{}, false
	}
	v, ok := s.sessions[digest(c.Value)]
	return v, ok && s.now().UnixMilli() < v.Expires
}
func (s *Server) phone(w http.ResponseWriter, r *http.Request) {
	s.mu.Lock()
	defer s.mu.Unlock()
	session, ok := s.session(r)
	if !ok {
		fail(w, 401, "请先用电脑上的二维码配对。")
		return
	}
	now := s.now().UnixMilli()
	switch {
	case r.Method == "GET" && r.URL.Path == "/api/device":
		state := s.state
		if now-state.LastSeen > 45000 {
			state.Ready = false
			state.Message = "电脑暂时离线。"
		}
		var jobs []Job
		for _, j := range s.jobs {
			if j.SessionID == session.ID {
				s.expire(j)
				jobs = append(jobs, phoneJob(j))
			}
		}
		sort.Slice(jobs, func(i, j int) bool { return jobs[i].CreatedAt > jobs[j].CreatedAt })
		if len(jobs) > 20 {
			jobs = jobs[:20]
		}
		writeJSON(w, 200, map[string]any{"device": state, "jobs": jobs})
	case r.Method == "POST" && r.URL.Path == "/api/jobs":
		var p Parameters
		if !decode(w, r, &p) {
			return
		}
		key := r.Header.Get("Idempotency-Key")
		if len(key) < 16 || len(key) > 128 || !p.Valid() {
			fail(w, 400, "扫描参数或请求编号无效。")
			return
		}
		for _, j := range s.jobs {
			if j.SessionID == session.ID && j.RequestKey == key {
				if j.Parameters != p {
					fail(w, 409, "同一请求编号的参数不能改变。")
					return
				}
				writeJSON(w, 200, phoneJob(j))
				return
			}
		}
		if !s.state.Ready || now-s.state.LastSeen > 45000 {
			fail(w, 409, "电脑或扫描仪尚未就绪，请查看设备状态。")
			return
		}
		for _, j := range s.jobs {
			s.expire(j)
			if !terminal(j.Status) {
				fail(w, 409, "扫描仪正在处理另一个任务。")
				return
			}
		}
		j := &Job{ID: Token(), SessionID: session.ID, RequestKey: key, Parameters: p, Status: "pending", Message: "等待电脑接收", CreatedAt: now, ExpiresAt: now + 20000, Files: []Artifact{}}
		if err := s.saveJob(j); err != nil {
			fail(w, 500, "任务保存失败，尚未开始扫描。")
			return
		}
		s.jobs[j.ID] = j
		s.signal()
		writeJSON(w, 202, phoneJob(j))
	case strings.HasPrefix(r.URL.Path, "/api/jobs/"):
		parts := strings.Split(strings.TrimPrefix(r.URL.Path, "/api/jobs/"), "/")
		j := s.jobs[parts[0]]
		if j == nil || j.SessionID != session.ID {
			http.NotFound(w, r)
			return
		}
		s.expire(j)
		switch {
		case r.Method == "GET" && len(parts) == 1:
			writeJSON(w, 200, phoneJob(j))
		case r.Method == "POST" && len(parts) == 2 && parts[1] == "cancel":
			if terminal(j.Status) {
				writeJSON(w, 200, phoneJob(j))
				return
			}
			old := *j
			j.CancelRequested = true
			if j.Status == "pending" {
				j.Status = "cancelled"
				j.Message = "扫描已取消。"
			}
			if err := s.saveJob(j); err != nil {
				*j = old
				fail(w, 500, "取消请求未保存，请重试。")
				return
			}
			s.signal()
			writeJSON(w, 200, phoneJob(j))
		case (r.Method == "GET" || r.Method == "HEAD") && len(parts) == 3 && parts[1] == "files":
			n, err := strconv.Atoi(parts[2])
			if err != nil || n < 0 || n >= len(j.Files) {
				http.NotFound(w, r)
				return
			}
			a := j.Files[n]
			file, err := os.Open(a.Path)
			if err != nil {
				fail(w, 404, "文件在电脑上不可用。")
				return
			}
			defer file.Close()
			info, err := file.Stat()
			if err != nil || !info.Mode().IsRegular() {
				fail(w, 404, "文件不可用。")
				return
			}
			disposition := "inline"
			if r.URL.Query().Get("download") == "1" {
				disposition = "attachment"
			}
			w.Header().Set("Content-Disposition", mime.FormatMediaType(disposition, map[string]string{"filename": a.Name}))
			w.Header().Set("Content-Type", mime.TypeByExtension(filepath.Ext(a.Name)))
			// Release the shared lock during potentially slow mobile downloads.
			s.mu.Unlock()
			http.ServeContent(w, r, a.Name, info.ModTime(), file)
			s.mu.Lock()
		default:
			http.NotFound(w, r)
		}
	default:
		http.NotFound(w, r)
	}
}
func (s *Server) expire(j *Job) {
	unconfirmed := j.Status == "accepted" && j.Sequence == 0
	if (j.Status == "pending" || unconfirmed) && s.now().UnixMilli() > j.ExpiresAt {
		old := *j
		j.Status = "expired"
		j.Message = "电脑未及时接收，请确认原稿后重新扫描。"
		if unconfirmed {
			// Do not start an old scan after a prolonged outage. A durable desktop
			// result can still reconcile this interrupted job through terminal events.
			j.Status = "interrupted"
			j.Message = "电脑接收确认未完成，请在电脑核对任务结果后重新发起。"
		}
		if s.saveJob(j) != nil {
			*j = old
		}
	}
}
func (s *Server) control(w http.ResponseWriter, r *http.Request) {
	if r.Method == "GET" && r.URL.Path == "/control/next" {
		s.next(w, r)
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	switch {
	case r.Method == "POST" && r.URL.Path == "/control/config":
		var v struct {
			Origin string `json:"origin"`
		}
		if !decode(w, r, &v) {
			return
		}
		if !validOrigin(v.Origin) {
			fail(w, 400, "公网地址必须是 HTTPS 根地址。")
			return
		}
		if err := s.configureOrigin(v.Origin); err != nil {
			fail(w, 500, "公网地址或会话保存失败。")
			return
		}
		writeJSON(w, 200, map[string]bool{"ok": true})
	case r.Method == "POST" && r.URL.Path == "/control/state":
		var state DeviceState
		if !decode(w, r, &state) {
			return
		}
		state.LastSeen = s.now().UnixMilli()
		s.state = state
		s.signal()
		writeJSON(w, 200, map[string]bool{"ok": true})
	case r.Method == "POST" && r.URL.Path == "/control/tickets":
		ticket := Token()
		expiry := s.now().Add(2 * time.Minute).UnixMilli()
		s.tickets[digest(ticket)] = expiry
		writeJSON(w, 200, map[string]any{"ticket": ticket, "expires": expiry})
	case r.Method == "GET" && r.URL.Path == "/control/pairings":
		var pending []pairing
		for _, p := range s.pairings {
			if p.Status == "pending" && p.Expires > s.now().UnixMilli() {
				pending = append(pending, *p)
			}
		}
		sort.Slice(pending, func(i, j int) bool { return pending[i].ID < pending[j].ID })
		writeJSON(w, 200, pending)
	case r.Method == "POST" && strings.HasPrefix(r.URL.Path, "/control/pairings/"):
		id := strings.TrimPrefix(r.URL.Path, "/control/pairings/")
		p := s.pairings[id]
		if p == nil || p.Status != "pending" || p.Expires < s.now().UnixMilli() {
			fail(w, 404, "配对请求已失效。")
			return
		}
		var v struct {
			Approve bool `json:"approve"`
		}
		if !decode(w, r, &v) {
			return
		}
		if !v.Approve {
			p.Status = "rejected"
			writeJSON(w, 200, map[string]bool{"ok": true})
			return
		}
		token := Token()
		session := Session{ID: Token(), Name: p.Name, Hash: digest(token), Expires: s.now().Add(30 * 24 * time.Hour).UnixMilli()}
		if err := s.save("session", session.Hash, session); err != nil {
			fail(w, 500, "配对保存失败。")
			return
		}
		s.sessions[session.Hash] = session
		p.Status = "approved"
		p.SessionToken = token
		writeJSON(w, 200, map[string]bool{"ok": true})
	case r.Method == "GET" && r.URL.Path == "/control/sessions":
		var items []map[string]string
		for _, v := range s.sessions {
			if v.Expires > s.now().UnixMilli() {
				items = append(items, map[string]string{"id": v.ID, "name": v.Name})
			}
		}
		sort.Slice(items, func(i, j int) bool { return items[i]["id"] < items[j]["id"] })
		writeJSON(w, 200, items)
	case r.Method == "POST" && strings.HasPrefix(r.URL.Path, "/control/sessions/") && strings.HasSuffix(r.URL.Path, "/revoke"):
		id := strings.TrimSuffix(strings.TrimPrefix(r.URL.Path, "/control/sessions/"), "/revoke")
		for hash, v := range s.sessions {
			if v.ID != id {
				continue
			}
			if v.Expires > s.now().UnixMilli() {
				v.Expires = 0
				if err := s.save("session", hash, v); err != nil {
					fail(w, 500, "撤销失败。")
					return
				}
				s.sessions[hash] = v
			}
			writeJSON(w, 200, map[string]bool{"ok": true})
			return
		}
		fail(w, 404, "找不到这部手机的配对记录。")
	case r.Method == "POST" && r.URL.Path == "/control/revoke":
		for hash, v := range s.sessions {
			v.Expires = 0
			if e := s.save("session", hash, v); e != nil {
				fail(w, 500, "撤销失败。")
				return
			}
			s.sessions[hash] = v
		}
		writeJSON(w, 200, map[string]bool{"ok": true})
	case r.Method == "POST" && strings.HasPrefix(r.URL.Path, "/control/jobs/"):
		parts := strings.Split(strings.TrimPrefix(r.URL.Path, "/control/jobs/"), "/")
		if len(parts) != 2 {
			http.NotFound(w, r)
			return
		}
		j := s.jobs[parts[0]]
		if j == nil {
			http.NotFound(w, r)
			return
		}
		s.expire(j)
		switch parts[1] {
		case "claim":
			// The previous response may have been lost before the desktop admitted the job.
			if j.Status == "accepted" && j.Sequence == 0 && !j.CancelRequested {
				writeJSON(w, 200, phoneJob(j))
				return
			}
			if j.Status != "pending" || s.now().UnixMilli() > j.ExpiresAt {
				fail(w, 409, "任务已接收或已失效。")
				return
			}
			old := *j
			j.Status = "accepted"
			j.Message = "电脑已接收"
			if e := s.saveJob(j); e != nil {
				*j = old
				fail(w, 500, "接收确认未保存。")
				return
			}
			writeJSON(w, 200, phoneJob(j))
		case "cancel-ack":
			old := j.CancelDelivered
			j.CancelDelivered = true
			if e := s.saveJob(j); e != nil {
				j.CancelDelivered = old
				fail(w, 500, "取消确认未保存。")
				return
			}
			writeJSON(w, 200, map[string]bool{"ok": true})
		case "events":
			var e struct {
				Status   string     `json:"status"`
				Pages    int        `json:"pages"`
				Message  string     `json:"message"`
				Sequence int        `json:"sequence"`
				Files    []Artifact `json:"files"`
			}
			// Only authenticated desktop result manifests need the larger bounded body.
			if !decodeLimited(w, r, &e, 16<<20) {
				return
			}
			if e.Sequence <= j.Sequence {
				writeJSON(w, 200, map[string]bool{"ok": true})
				return
			}
			if stage(e.Status) < 1 || e.Pages < 0 || e.Pages > 10000 {
				fail(w, 400, "无效的任务状态。")
				return
			}
			if terminal(j.Status) && j.Status != "interrupted" {
				fail(w, 409, "任务已结束。")
				return
			}
			if j.Status == "interrupted" && !terminal(e.Status) {
				fail(w, 409, "中断任务只能核对最终结果。")
				return
			}
			if stage(e.Status) < stage(j.Status) && j.Status != "interrupted" {
				fail(w, 409, "任务状态不能回退。")
				return
			}
			if len(e.Files) > 10000 {
				fail(w, 400, "文件数量无效。")
				return
			}
			for _, a := range e.Files {
				ext := strings.ToLower(filepath.Ext(a.Path))
				if !filepath.IsAbs(a.Path) || (ext != ".pdf" && ext != ".jpg" && ext != ".jpeg") || filepath.Base(a.Path) != a.Name {
					fail(w, 400, "无效的结果文件。")
					return
				}
			}
			if e.Status == "succeeded" && (len(e.Files) == 0 || e.Pages < 1) {
				fail(w, 400, "缺少已保存的结果。")
				return
			}
			old := *j
			j.Status = e.Status
			j.Pages = e.Pages
			j.Message = e.Message
			j.Sequence = e.Sequence
			j.Files = e.Files
			if err := s.saveJob(j); err != nil {
				*j = old
				fail(w, 500, "状态保存失败。")
				return
			}
			writeJSON(w, 200, map[string]bool{"ok": true})
		default:
			http.NotFound(w, r)
		}
	default:
		http.NotFound(w, r)
	}
}
func (s *Server) next(w http.ResponseWriter, r *http.Request) {
	timer := time.NewTimer(s.wait)
	defer timer.Stop()
	for {
		s.mu.Lock()
		var jobs []*Job
		for _, j := range s.jobs {
			jobs = append(jobs, j)
		}
		sort.Slice(jobs, func(i, j int) bool { return jobs[i].CreatedAt < jobs[j].CreatedAt })
		var command any
		for _, j := range jobs {
			s.expire(j)
			if !terminal(j.Status) && j.CancelRequested && !j.CancelDelivered && s.now().UnixMilli()-j.LastCancelDelivery > 2000 {
				j.LastCancelDelivery = s.now().UnixMilli()
				command = map[string]any{"kind": "cancel", "job": phoneJob(j)}
				break
			}
			// Retry only live claims with no durable desktop event. Restarted jobs are
			// interrupted, and the desktop coordinator deduplicates this same ID.
			if j.Status == "pending" || (j.Status == "accepted" && j.Sequence == 0 && !j.CancelRequested && s.now().UnixMilli()-j.LastStartDelivery > 2000) {
				j.LastStartDelivery = s.now().UnixMilli()
				command = map[string]any{"kind": "start", "job": phoneJob(j)}
				break
			}
		}
		changed := s.changed
		s.mu.Unlock()
		if command != nil {
			writeJSON(w, 200, command)
			return
		}
		select {
		case <-r.Context().Done():
			return
		case <-timer.C:
			w.WriteHeader(204)
			return
		case <-changed:
		}
	}
}

// ListenAddress is reported to the parent process without credentials.
func ListenAddress(addr string) string { return fmt.Sprintf("http://%s", addr) }

// ConfigureOrigin is called before the public listener begins serving requests.
func (s *Server) ConfigureOrigin(origin string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.configureOrigin(origin)
}
func validOrigin(origin string) bool {
	u, err := url.Parse(origin)
	return err == nil && u.Scheme == "https" && u.Host != "" && u.User == nil && u.Path == "" && u.RawQuery == "" && u.Fragment == ""
}

// Caller holds s.mu. Persist revocation and origin atomically, then update memory.
func (s *Server) configureOrigin(origin string) error {
	if !validOrigin(origin) {
		return errors.New("invalid public origin")
	}
	tx, err := s.db.Begin()
	if err != nil {
		return err
	}
	defer tx.Rollback()
	updated := make(map[string]Session)
	if s.origin != origin {
		for h, session := range s.sessions {
			session.Expires = 0
			body, err := json.Marshal(session)
			if err != nil {
				return err
			}
			if _, err = tx.Exec("UPDATE records SET body=? WHERE kind='session' AND id=?", body, h); err != nil {
				return err
			}
			updated[h] = session
		}
	}
	body, err := json.Marshal(struct {
		Origin string `json:"origin"`
	}{origin})
	if err != nil {
		return err
	}
	if _, err = tx.Exec("INSERT INTO records(kind,id,body) VALUES('config','origin',?) ON CONFLICT(kind,id) DO UPDATE SET body=excluded.body", body); err != nil {
		return err
	}
	if err = tx.Commit(); err != nil {
		return err
	}
	for h, session := range updated {
		s.sessions[h] = session
	}
	s.origin = origin
	return nil
}
