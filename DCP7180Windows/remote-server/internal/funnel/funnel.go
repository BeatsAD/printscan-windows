// Package funnel runs the embedded, persistent Tailscale endpoint. Scan contents
// are served locally over browser-to-device TLS, never through an HTTP proxy.
package funnel

import (
	"context"
	"crypto/tls"
	"errors"
	"net"
	"net/url"
	"os"
	"strings"
	"time"

	"tailscale.com/client/local"
	"tailscale.com/envknob"
	"tailscale.com/ipn"
	"tailscale.com/tsnet"
)

type Event struct {
	ActionURL string         `json:"actionUrl,omitempty"`
	Stage     string         `json:"stage,omitempty"`
	PublicURL string         `json:"publicUrl,omitempty"`
	Error     string         `json:"error,omitempty"`
	Account   *AccountStatus `json:"account,omitempty"`
	Done      bool           `json:"done,omitempty"`
}
type Status struct {
	AuthURL, Domain string
	Ready, Allowed  bool
}
type Backend interface {
	Status(context.Context) (Status, error)
	Enable(context.Context) (string, error)
	Listen() (net.Listener, error)
}
type Node struct {
	server *tsnet.Server
	client *local.Client
}

func New(directory string) (*Node, error) {
	// No provider log upload, auth key environment inheritance, exit-node,
	// subnet route, SSH, or generic proxy is required by this application.
	envknob.SetNoLogsNoSupport()
	if err := os.MkdirAll(directory, 0700); err != nil {
		return nil, err
	}
	s := &tsnet.Server{Dir: directory, Hostname: "printer-scan", UserLogf: func(string, ...any) {}, Logf: func(string, ...any) {}}
	for _, key := range []string{"TS_AUTHKEY", "TS_AUTH_KEY", "TS_CLIENT_SECRET", "TS_CLIENT_ID", "TS_ID_TOKEN", "TSNET_FORCE_LOGIN"} {
		os.Unsetenv(key)
	}
	lc, err := s.LocalClient()
	if err != nil {
		s.Close()
		return nil, err
	}
	return &Node{server: s, client: lc}, nil
}
func (n *Node) Close() error { return n.server.Close() }
func (n *Node) Status(ctx context.Context) (Status, error) {
	s, err := n.client.StatusWithoutPeers(ctx)
	if err != nil {
		return Status{}, err
	}
	v := Status{AuthURL: s.AuthURL, Ready: s.BackendState == "Running"}
	if len(s.CertDomains) > 0 {
		v.Domain = s.CertDomains[0]
	}
	v.Allowed = s.Self != nil && ipn.CheckFunnelAccess(443, s.Self) == nil
	return v, nil
}
func (n *Node) Enable(ctx context.Context) (string, error) {
	v, err := n.client.QueryFeature(ctx, "funnel")
	if err != nil {
		return "", err
	}
	return v.URL, nil
}
func (n *Node) Listen() (net.Listener, error) {
	return n.server.ListenFunnel("tcp", ":443", tsnet.FunnelOnly(), tsnet.FunnelTLSConfig(&tls.Config{MinVersion: tls.VersionTLS12, GetCertificate: n.client.GetCertificate}))
}
func ValidActionURL(raw string) bool {
	u, err := url.Parse(raw)
	return err == nil && u.Scheme == "https" && (u.Host == "login.tailscale.com" || u.Host == "tailscale.com") && u.User == nil && u.Fragment == ""
}
func Origin(domain string) (string, error) {
	if !strings.HasSuffix(domain, ".ts.net") || strings.ContainsAny(domain, "/:@?#\\ \t\r\n") {
		return "", errors.New("invalid_endpoint")
	}
	for _, label := range strings.Split(domain, ".") {
		if len(label) == 0 || len(label) > 63 || label[0] == '-' || label[len(label)-1] == '-' {
			return "", errors.New("invalid_endpoint")
		}
		for _, c := range label {
			if !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-') {
				return "", errors.New("invalid_endpoint")
			}
		}
	}
	return "https://" + domain, nil
}

// Connect waits for the user's login and Funnel consent. It never falls back
// to a provider-terminated HTTP tunnel if a private-content connection fails.
func Connect(ctx context.Context, backend Backend, emit func(Event), configure func(string) error) (net.Listener, string, error) {
	return connect(ctx, backend, emit, configure, 1500*time.Millisecond)
}
func connect(ctx context.Context, backend Backend, emit func(Event), configure func(string) error, interval time.Duration) (net.Listener, string, error) {
	var lastAction string
	var nextEnable time.Time
	for {
		if err := ctx.Err(); err != nil {
			return nil, "", err
		}
		status, err := backend.Status(ctx)
		if err != nil {
			return nil, "", errors.New("network_unavailable")
		}
		if status.AuthURL != "" && status.AuthURL != lastAction {
			if !ValidActionURL(status.AuthURL) {
				return nil, "", errors.New("invalid_action")
			}
			lastAction = status.AuthURL
			emit(Event{ActionURL: lastAction, Stage: "login"})
		}
		if status.Ready {
			if status.Allowed && status.Domain != "" {
				origin, err := Origin(status.Domain)
				if err != nil {
					return nil, "", err
				}
				// Apply origin/revocation durably before accepting any public request.
				if err := configure(origin); err != nil {
					return nil, "", errors.New("config_failed")
				}
				listener, err := backend.Listen()
				if err != nil {
					return nil, "", errors.New("funnel_unavailable")
				}
				return listener, origin, nil
			}
			if time.Now().After(nextEnable) {
				action, err := backend.Enable(ctx)
				if err != nil {
					return nil, "", errors.New("feature_unavailable")
				}
				if action != "" && action != lastAction {
					if !ValidActionURL(action) {
						return nil, "", errors.New("invalid_action")
					}
					lastAction = action
					emit(Event{ActionURL: action, Stage: "funnel"})
				}
				nextEnable = time.Now().Add(30 * time.Second)
			}
		}
		timer := time.NewTimer(interval)
		select {
		case <-ctx.Done():
			timer.Stop()
			return nil, "", ctx.Err()
		case <-timer.C:
		}
	}
}
