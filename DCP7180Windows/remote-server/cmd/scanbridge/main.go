package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"sync"
	"syscall"
	"time"

	"dcp7180/scanbridge/internal/bridge"
	"dcp7180/scanbridge/internal/funnel"
)

func main() {
	db := flag.String("database", "", "SQLite file")
	stateDir := flag.String("network-state", "", "Persistent embedded-network state directory (enables Funnel)")
	accountAction := flag.String("account-action", "", "Read account status, log in, or log out without opening a public listener")
	flag.Parse()
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()
	var outputMu sync.Mutex
	emit := func(v any) { outputMu.Lock(); defer outputMu.Unlock(); json.NewEncoder(os.Stdout).Encode(v) }
	if *accountAction != "" {
		manageAccount(ctx, *stateDir, *accountAction, func(e funnel.Event) { emit(e) })
		return
	}
	if *db == "" {
		log.Fatal("database path required")
	}
	b, err := bridge.New(bridge.Options{AdminToken: os.Getenv("SCAN_BRIDGE_TOKEN"), Database: *db})
	if err != nil {
		log.Fatal("cannot open scan bridge database")
	}
	defer b.Close()
	l, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		log.Fatal("cannot listen on loopback")
	}
	srv := &http.Server{Handler: b, ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 40 * time.Second, IdleTimeout: 65 * time.Second, MaxHeaderBytes: 16384}
	emit(map[string]string{"url": bridge.ListenAddress(l.Addr().String())})
	if *stateDir != "" {
		go func() {
			node, err := funnel.New(*stateDir)
			if err != nil {
				emit(funnel.Event{Error: "network_state_failed"})
				cancel()
				return
			}
			defer node.Close()
			accountCtx, stopAccount := context.WithCancel(ctx)
			defer stopAccount()
			go node.WatchAccount(accountCtx, func(e funnel.Event) { emit(e) })
			startup, stop := context.WithTimeout(ctx, 10*time.Minute)
			defer stop()
			listener, origin, err := funnel.Connect(startup, node, func(e funnel.Event) { emit(e) }, b.ConfigureOrigin)
			if err != nil {
				emit(funnel.Event{Error: err.Error()})
				cancel()
				return
			}
			defer listener.Close()
			public := &http.Server{Handler: b.PublicHandler(origin), ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 40 * time.Second, IdleTimeout: 65 * time.Second, MaxHeaderBytes: 16384}
			go func() { <-ctx.Done(); public.Close() }()
			emit(funnel.Event{PublicURL: origin})
			if err := public.Serve(listener); err != nil && err != http.ErrServerClosed {
				emit(funnel.Event{Error: "funnel_stopped"})
				cancel()
			}
		}()
	}
	go func() {
		<-ctx.Done()
		shutdown, c := context.WithTimeout(context.Background(), 3*time.Second)
		defer c()
		srv.Shutdown(shutdown)
	}()
	if err = srv.Serve(l); err != nil && err != http.ErrServerClosed {
		log.Fatal("scan bridge stopped")
	}
}

func manageAccount(ctx context.Context, stateDir, action string, emit func(funnel.Event)) {
	if stateDir == "" || (action != "status" && action != "login" && action != "logout") {
		emit(funnel.Event{Error: "account_operation_failed"})
		return
	}
	if action != "login" {
		if _, err := os.Stat(filepath.Join(stateDir, "tailscaled.state")); os.IsNotExist(err) {
			emit(funnel.Event{Account: &funnel.AccountStatus{State: "signedOut"}, Done: true})
			return
		}
	}
	node, err := funnel.New(stateDir)
	if err != nil {
		emit(funnel.Event{Error: "network_state_failed"})
		return
	}
	defer node.Close()
	timeout := 15 * time.Second
	if action == "login" {
		timeout = 10 * time.Minute
	}
	operation, finish := context.WithTimeout(ctx, timeout)
	defer finish()
	account, err := accountResult(operation, node, action, emit)
	if err != nil {
		// Logout can stop the local node even when the server could not confirm it.
		readCtx, finishRead := context.WithTimeout(ctx, 2*time.Second)
		defer finishRead()
		if status, readErr := node.Account(readCtx); readErr == nil {
			emit(funnel.Event{Account: &status})
		}
		emit(funnel.Event{Error: "account_" + action + "_failed"})
		return
	}
	emit(funnel.Event{Account: &account, Done: true})
}

type accountNode interface {
	Account(context.Context) (funnel.AccountStatus, error)
	Logout(context.Context) error
	Login(context.Context, func(funnel.Event)) (funnel.AccountStatus, error)
}

func accountResult(ctx context.Context, node accountNode, action string, emit func(funnel.Event)) (funnel.AccountStatus, error) {
	switch action {
	case "status":
		return node.Account(ctx)
	case "login":
		return node.Login(ctx, emit)
	case "logout":
		if err := node.Logout(ctx); err != nil {
			return funnel.AccountStatus{}, err
		}
		return funnel.AccountStatus{State: "signedOut"}, nil
	default:
		return funnel.AccountStatus{}, errors.New("invalid account operation")
	}
}
