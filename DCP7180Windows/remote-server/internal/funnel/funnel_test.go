package funnel

import (
	"context"
	"errors"
	"net"
	"testing"
	"time"
)

type fakeBackend struct {
	states               []Status
	action               string
	listened, configured bool
	err                  error
}

func (f *fakeBackend) Status(context.Context) (Status, error) {
	if f.err != nil {
		return Status{}, f.err
	}
	v := f.states[0]
	if len(f.states) > 1 {
		f.states = f.states[1:]
	}
	return v, nil
}
func (f *fakeBackend) Enable(context.Context) (string, error) { return f.action, nil }
func (f *fakeBackend) Listen() (net.Listener, error) {
	f.listened = true
	if !f.configured {
		return nil, errors.New("origin not yet committed")
	}
	return net.Listen("tcp4", "127.0.0.1:0")
}
func TestLoginAndFunnelConsentBeforePublicListening(t *testing.T) {
	f := &fakeBackend{states: []Status{{AuthURL: "https://login.tailscale.com/a/example"}, {Ready: true}, {Ready: true, Allowed: true, Domain: "printer-scan.example.ts.net"}}, action: "https://login.tailscale.com/f/funnel"}
	var events []Event
	ln, origin, err := connect(context.Background(), f, func(e Event) { events = append(events, e) }, func(origin string) error { f.configured = true; return nil }, time.Millisecond)
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	if origin != "https://printer-scan.example.ts.net" || len(events) != 2 || events[0].Stage != "login" || events[1].Stage != "funnel" {
		t.Fatalf("unexpected startup flow: %q %+v", origin, events)
	}
}
func TestStoredIdentityNeedsNoLoginAction(t *testing.T) {
	f := &fakeBackend{states: []Status{{Ready: true, Allowed: true, Domain: "printer-scan.example.ts.net"}}}
	ln, _, err := connect(context.Background(), f, func(Event) { t.Error("unexpected fresh login") }, func(string) error { f.configured = true; return nil }, time.Millisecond)
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
}
func TestFailedTrustPersistenceNeverOpensPublicListener(t *testing.T) {
	f := &fakeBackend{states: []Status{{Ready: true, Allowed: true, Domain: "printer-scan.example.ts.net"}}}
	_, _, err := connect(context.Background(), f, func(Event) {}, func(string) error { return errors.New("storage full") }, time.Millisecond)
	if err == nil || f.listened {
		t.Fatal("listener exposed before trust was saved")
	}
}
func TestCancelWhileWaitingForLogin(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	f := &fakeBackend{states: []Status{{AuthURL: "https://login.tailscale.com/a/example"}}}
	_, _, err := connect(ctx, f, func(Event) { cancel() }, func(string) error { t.Fatal("configured without login"); return nil }, time.Millisecond)
	if !errors.Is(err, context.Canceled) || f.listened {
		t.Fatal("cancel ignored")
	}
}
func TestUntrustedLoginLinkAndEndpointAreRejected(t *testing.T) {
	for _, raw := range []string{"http://login.tailscale.com/a/test", "https://login.tailscale.com.evil.test/a/test", "https://user@login.tailscale.com/a/test", "https://login.tailscale.com:444/a/test", "file:///tmp/test"} {
		if ValidActionURL(raw) {
			t.Errorf("accepted %q", raw)
		}
	}
	for _, domain := range []string{"evil.test", "evil.ts.net/escape", "evil.ts.net:443", "-evil.ts.net", "evil..ts.net", "evil.ts.net\\escape", "evil.ts.net\r\n"} {
		if _, err := Origin(domain); err == nil {
			t.Errorf("accepted %q", domain)
		}
	}
}
func TestNetworkFailureDoesNotFallBackToAnotherTunnel(t *testing.T) {
	f := &fakeBackend{err: errors.New("offline")}
	_, _, err := connect(context.Background(), f, func(Event) {}, func(string) error { t.Fatal("unexpected configure"); return nil }, time.Millisecond)
	if err == nil || f.listened {
		t.Fatal("network failure was not closed")
	}
}
