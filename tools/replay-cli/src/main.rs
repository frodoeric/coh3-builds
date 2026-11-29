use std::env;
use std::fs;
use std::process::ExitCode;

fn main() -> ExitCode {
    let path = match env::args().nth(1) {
        Some(p) => p,
        None => {
            eprintln!("usage: replay-cli <path-to-replay.rec>");
            return ExitCode::FAILURE;
        }
    };

    let bytes = match fs::read(&path) {
        Ok(b) => b,
        Err(e) => {
            eprintln!("failed to read '{path}': {e}");
            return ExitCode::FAILURE;
        }
    };

    let replay = match vault::Replay::from_bytes(&bytes) {
        Ok(r) => r,
        Err(e) => {
            eprintln!("failed to parse replay '{path}': {e:?}");
            return ExitCode::FAILURE;
        }
    };

    match serde_json::to_string(&replay) {
        Ok(json) => {
            println!("{json}");
            ExitCode::SUCCESS
        }
        Err(e) => {
            eprintln!("failed to serialize replay '{path}': {e}");
            ExitCode::FAILURE
        }
    }
}
